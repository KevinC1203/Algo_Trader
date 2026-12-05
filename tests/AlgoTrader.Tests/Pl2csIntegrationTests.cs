using AlgoTrader.Application.Abstractions;
using AlgoTrader.Application.Backtesting;
using AlgoTrader.Application.Market;
using AlgoTrader.Application.Strategies;
using AlgoTrader.Domain.Backtest;
using AlgoTrader.Domain.Market;
using AlgoTrader.Infrastructure;
using AlgoTrader.Infrastructure.PowerLanguage;
using AlgoTrader.Infrastructure.Storage;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace AlgoTrader.Tests;

public class Pl2csIntegrationTests
{
    private const string Study = """
        inputs: length(1);
        if currentbar > length and close > open then
            buy("Go") 1 contracts next bar at market;
        if marketposition = 1 and close < open then
            sell("Out") this bar on close;
        """;

    [Fact]
    public async Task Di_compiles_an_el_study_and_the_pl2cs_engine_closes_a_trade()
    {
        using var provider = Build(PowerLanguageEngineOptions.Pl2cs);
        var compiler = provider.GetRequiredService<IPowerLanguageCompiler>();
        Assert.IsType<Pl2csPowerLanguageCompiler>(compiler);
        var compiled = await compiler.CompileAsync(new PowerLanguageSource("CrossClose", Study));
        Assert.True(compiled.Success, string.Join("; ", compiled.Diagnostics));
        Assert.Equal("length", Assert.Single(compiled.Inputs!).Name);
        Assert.Equal(1d, compiled.Inputs![0].Value);

        var overridden = compiled.CreateWithInputs!(new Dictionary<string, double> { ["length"] = 100d });
        Assert.Equal(100d, overridden.Parameters.Single(input => input.Name == "length").Value);

        var data = Session();
        var engine = provider.GetRequiredService<IBacktestEngine>();
        var report = engine.Run(compiled.CreateStrategy!(), data, new BacktestConfig());
        var trade = Assert.Single(report.Trades);
        Assert.Equal("Go", trade.EntrySignal);
        Assert.Equal("Out", trade.ExitSignal);
        Assert.Equal("CrossClose", report.StrategyName);
        Assert.True(report.Equity.Count >= 2);
        var gross = (trade.ExitPrice - trade.EntryPrice) * Instrument.TaiwanIndexFutures.PointValue * trade.Quantity;
        Assert.Equal(gross, trade.Profit);

        var quiet = engine.Run(overridden, data, new BacktestConfig());
        Assert.Empty(quiet.Trades);

        var charged = engine.Run(
            compiled.CreateStrategy!(),
            data,
            new BacktestConfig { CommissionPerContractPerSide = 40, TransactionTaxRate = 2e-5, SlippagePoints = 1 });
        var taxed = Assert.Single(charged.Trades);
        var tax = 2e-5 * Instrument.TaiwanIndexFutures.PointValue * taxed.Quantity * (taxed.EntryPrice + taxed.ExitPrice);
        var slippage = 1d * Instrument.TaiwanIndexFutures.PointValue * taxed.Quantity * 2d;
        Assert.Equal(trade.Profit - 80d - tax - slippage, taxed.Profit, 6);
        Assert.Equal(trade.EntryPrice, taxed.EntryPrice);
        Assert.Equal(trade.ExitPrice, taxed.ExitPrice);

        var native = engine.Run(new DemoHoldStrategy(), data, new BacktestConfig());
        Assert.NotEmpty(native.Trades);

        var hosted = Assert.IsType<Pl2csHostedStrategy>(compiled.CreateStrategy());
        var barClose = new BacktestEngine(new MultiDataSynchronizer()).Run(hosted, data, new BacktestConfig());
        Assert.True(barClose.Orders.Count + barClose.Fills.Count > 0);
        hosted.RecordPaperFill(data.Primary.Bars[^1].Timestamp, data.Primary.Bars[^1].Close, 1);
    }

    [Fact]
    public async Task Optimizer_grid_passes_input_overrides_into_pl2cs()
    {
        using var provider = Build(PowerLanguageEngineOptions.Pl2cs);
        var compiled = await provider.GetRequiredService<IPowerLanguageCompiler>()
            .CompileAsync(new PowerLanguageSource("CrossClose", Study));
        Assert.True(compiled.Success, string.Join("; ", compiled.Diagnostics));
        var result = await provider.GetRequiredService<IParameterOptimizer>().OptimizeAsync(
            new OptimizationRequest(
                compiled.CreateWithInputs!,
                Session(),
                new BacktestConfig(),
                new Dictionary<string, IReadOnlyList<double>> { ["length"] = [1d, 100d] }));
        Assert.Contains(result.Trials, trial => trial.Parameters["length"] == 1d && trial.TradeCount == 1);
        Assert.Contains(result.Trials, trial => trial.Parameters["length"] == 100d && trial.TradeCount == 0);
    }

    [Fact]
    public async Task Legacy_engine_setting_keeps_the_interpreter()
    {
        using var provider = Build(PowerLanguageEngineOptions.Legacy);
        Assert.IsType<PowerLanguageCompiler>(provider.GetRequiredService<IPowerLanguageCompiler>());
        Assert.IsType<BacktestEngine>(provider.GetRequiredService<IBacktestEngine>());
        var compiled = await provider.GetRequiredService<IPowerLanguageCompiler>()
            .CompileAsync(new PowerLanguageSource("Tiny", "buy(\"LE\") next bar at market;"));
        Assert.True(compiled.Success, string.Join("; ", compiled.Diagnostics));
        Assert.IsNotType<Pl2csHostedStrategy>(compiled.CreateStrategy!());
    }

    [Fact]
    public async Task Sample_entry_matches_are_reported_when_the_export_is_present()
    {
        var root = Environment.GetEnvironmentVariable("ALGOTRADER_MC_SAMPLES");
        if (string.IsNullOrWhiteSpace(root))
        {
            root = Environment.GetEnvironmentVariable("PL2CS_MC_SAMPLES");
        }

        if (string.IsNullOrWhiteSpace(root))
        {
            root = "/tmp/mc-samples";
        }

        if (!Directory.Exists(root))
        {
            return;
        }

        var trades = System.Text.Json.JsonSerializer.Deserialize<List<McLeg>>(
            File.ReadAllText(Path.Combine(FindRepo(), "tests", "AlgoTrader.Tests", "Fixtures", "PowerLanguage", "mc-trades.json")),
            new System.Text.Json.JsonSerializerOptions { PropertyNameCaseInsensitive = true })!;
        using var provider = Build(PowerLanguageEngineOptions.Pl2cs);
        var pl2cs = provider.GetRequiredService<IPowerLanguageCompiler>();
        var engine = provider.GetRequiredService<IBacktestEngine>();
        var legacyCompiler = new PowerLanguageCompiler(new CustomFunctionRegistry());
        var legacyEngine = new BacktestEngine(new MultiDataSynchronizer());
        foreach (var (name, file, barsFile, minutes) in new[]
        {
            ("OB", "OB.txt", "TX~ 14 min.txt", 14),
            ("TX_SX", "TX_SX.txt", "TX~ 5 分鐘.txt", 5),
            ("TX_EKel14", "TX_EKel14.txt", "TX~ 14 分鐘.txt", 14),
        })
        {
            var source = File.ReadAllText(Path.Combine(root, file));
            var bars = MultiChartsBarParser.Parse(File.ReadAllText(Path.Combine(root, barsFile)));
            var streams = new List<DataStream>
            {
                new(1, Instrument.TaiwanIndexFutures, Timeframe.Minutes(minutes), bars),
            };
            if (name == "TX_EKel14")
            {
                var data2 = MultiChartsBarParser.Parse(File.ReadAllText(Path.Combine(root, "TX~ 56 分鐘.txt")));
                streams.Add(new DataStream(2, Instrument.TaiwanIndexFutures, Timeframe.Minutes(56), data2));
            }

            var data = new MultiDataSeries(streams);
            var golden = trades.Where(leg => leg.Strategy == name && leg.Action.StartsWith("Enter", StringComparison.Ordinal)).ToList();
            var beforeCompiled = await legacyCompiler.CompileAsync(new PowerLanguageSource(name, source, file));
            Assert.True(beforeCompiled.Success, string.Join("; ", beforeCompiled.Diagnostics));
            var before = legacyEngine.Run(beforeCompiled.CreateStrategy!(), data, new BacktestConfig());
            var afterCompiled = await pl2cs.CompileAsync(new PowerLanguageSource(name, source, file));
            Assert.True(afterCompiled.Success, string.Join("; ", afterCompiled.Diagnostics));
            var afterStrategy = afterCompiled.CreateStrategy!();
            var after = engine.Run(afterStrategy, data, new BacktestConfig());
            var beforeHits = Match(golden, before, minutes);
            var afterHits = Match(golden, after, minutes);
            Console.WriteLine(
                $"{name} entry match before {beforeHits}/{golden.Count} (trades {before.Trades.Count}, net {before.NetProfit:0}) after {afterHits}/{golden.Count} (trades {after.Trades.Count}, net {after.NetProfit:0})");
            Assert.NotEmpty(after.Trades);

            if (name == "TX_EKel14" && afterStrategy is Pl2csHostedStrategy hosted)
            {
                hosted.SpecifiedMaxBarsBack = 300;
                var specified = engine.Run(hosted, data, new BacktestConfig());
                Console.WriteLine(
                    $"TX_EKel14 entry match after MaxBarsBack 300 {Match(golden, specified, minutes)}/{golden.Count} (trades {specified.Trades.Count}, net {specified.NetProfit:0})");
            }
        }
    }

    private static int Match(IReadOnlyList<McLeg> golden, BacktestReport report, int minutes) =>
        golden.Count(leg => report.Trades.Any(trade =>
            trade.EntrySignal == leg.Signal &&
            Math.Abs((trade.EntryTime - leg.Stamp()).TotalMinutes) <= minutes &&
            Math.Abs(trade.EntryPrice - leg.Price) <= 1));

    private static MultiDataSeries Session()
    {
        var start = new DateTimeOffset(2024, 10, 29, 9, 0, 0, TimeSpan.FromHours(8));
        var bars = new List<Bar>();
        for (var i = 0; i < 53; i++)
        {
            var time = start.AddMinutes(i);
            bars.Add(i switch
            {
                51 => new Bar(time, 100, 110, 100, 110, 1),
                52 => new Bar(time, 110, 110, 90, 95, 1),
                _ => new Bar(time, 100, 100, 100, 100, 1),
            });
        }

        return new MultiDataSeries([new DataStream(1, Instrument.TaiwanIndexFutures, Timeframe.Minutes(1), bars)]);
    }

    private static ServiceProvider Build(string engine)
    {
        var root = Path.Combine(Path.GetTempPath(), "algotrader-pl2cs-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["PowerLanguage:Engine"] = engine,
            ["Storage:SqlitePath"] = Path.Combine(root, "market.db"),
            ["Storage:ResearchPath"] = Path.Combine(root, "research"),
        }).Build();
        var services = new ServiceCollection();
        services.AddAlgoTraderInfrastructure(configuration);
        return services.BuildServiceProvider();
    }

    private static string FindRepo()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "AlgoTrader.slnx")))
            {
                return dir.FullName;
            }

            dir = dir.Parent;
        }

        throw new DirectoryNotFoundException("AlgoTrader.slnx was not found.");
    }

    private sealed class McLeg
    {
        public string Strategy { get; set; } = "";
        public string Action { get; set; } = "";
        public string Signal { get; set; } = "";
        public string Date { get; set; } = "";
        public string Time { get; set; } = "";
        public double Price { get; set; }

        public DateTimeOffset Stamp() => new(DateTime.Parse($"{Date} {Time}"), TimeSpan.FromHours(8));
    }
}
