using AlgoTrader.Application.Abstractions;
using AlgoTrader.Application.Backtesting;
using AlgoTrader.Application.Market;
using AlgoTrader.Application.PowerLanguage;
using AlgoTrader.Domain.Backtest;
using AlgoTrader.Domain.Market;
using AlgoTrader.Domain.Trading;
using AlgoTrader.Infrastructure.PineScript;
using AlgoTrader.Infrastructure.PowerLanguage;
using AlgoTrader.Infrastructure.Storage;
using Microsoft.Extensions.Options;

namespace AlgoTrader.Tests;

public class Phase1Tests
{
    private static string StrategySource(string name) =>
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "Fixtures", "PowerLanguage", name));

    [Theory]
    [InlineData("OB.txt", "OB")]
    [InlineData("TX_SX.txt", "TX_SX")]
    [InlineData("TX_EKel14.txt", "TX_EKel14")]
    public async Task Kevin_studies_compile_to_IStrategy(string file, string name)
    {
        var compiler = new PowerLanguageCompiler(new CustomFunctionRegistry());
        var result = await compiler.CompileAsync(new PowerLanguageSource(name, StrategySource(file), file));
        Assert.True(result.Success, string.Join("; ", result.Diagnostics));
        Assert.NotNull(result.CreateStrategy);
        var strategy = result.CreateStrategy!();
        Assert.Equal(name, strategy.Name);
    }

    [Fact]
    public async Task Cross_and_per_bar_stop_match_the_engine_rules()
    {
        const string source = """
            vars: armed(0);
            if close cross below 100 then armed = 1;
            if armed = 1 and marketposition = 0 then
                buy("LE") 1 contracts next bar at market;
            if marketposition = 1 and time < 1200 then
                setstoploss(1000);
            """;
        var result = await new PowerLanguageCompiler(new CustomFunctionRegistry())
            .CompileAsync(new PowerLanguageSource("Cross", source));
        Assert.True(result.Success, string.Join("; ", result.Diagnostics));
        var report = new BacktestEngine(new MultiDataSynchronizer()).Run(
            result.CreateStrategy!(),
            TestSupport.Series(
                TestSupport.Bar("2024-01-02T09:00:00+08:00", 110, 112, 108, 111),
                TestSupport.Bar("2024-01-02T09:05:00+08:00", 105, 106, 99, 100),
                TestSupport.Bar("2024-01-02T09:10:00+08:00", 99, 100, 90, 95),
                TestSupport.Bar("2024-01-02T09:15:00+08:00", 96, 97, 80, 90)),
            new BacktestConfig());

        // Bar 1 close 100 does not cross below 100 (needs a strict cross). Bar 2 close 99 does.
        // Entry fills on bar 3 open at 96. Stop of 5 points is 91, and the 80 low fills it.
        var trade = Assert.Single(report.Trades);
        Assert.Equal("LE", trade.EntrySignal);
        Assert.Equal(96d, trade.EntryPrice);
        Assert.Equal(91d, trade.ExitPrice);
        Assert.Equal("Stop Loss", trade.ExitSignal);
    }

    [Fact]
    public async Task CloseD2_aliases_CloseD_and_data2_reads_the_closed_bar()
    {
        const string source = """
            vars: level(0);
            if currentbar > 1 then level = CloseD2(1);
            if close of data2 > 0 and level > 0 and marketposition = 0 and close > level then
                buy("L") next bar at market;
            """;
        var compiled = await new PowerLanguageCompiler(new CustomFunctionRegistry())
            .CompileAsync(new PowerLanguageSource("Data2", source));
        Assert.True(compiled.Success, string.Join("; ", compiled.Diagnostics));
        var primary = new[]
        {
            TestSupport.Bar("2024-01-02T10:00:00+08:00", 10, 10, 10, 10),
            TestSupport.Bar("2024-01-03T10:00:00+08:00", 12, 12, 12, 12),
            TestSupport.Bar("2024-01-03T10:10:00+08:00", 20, 20, 20, 20),
            TestSupport.Bar("2024-01-03T10:15:00+08:00", 21, 21, 21, 21),
        };
        var secondary = new[]
        {
            TestSupport.Bar("2024-01-03T10:10:00+08:00", 10, 30, 10, 30),
        };
        var data = new MultiDataSeries(
        [
            new DataStream(1, Instrument.TaiwanIndexFutures, Timeframe.Minutes(5), primary),
            new DataStream(2, Instrument.TaiwanIndexFutures, Timeframe.Minutes(10), secondary),
        ]);
        var report = new BacktestEngine(new MultiDataSynchronizer()).Run(compiled.CreateStrategy!(), data, new BacktestConfig());
        Assert.NotEmpty(report.Orders);
    }

    [Fact]
    public async Task Ob_runs_on_the_sample_window_and_keeps_tick_aligned_fills()
    {
        var bars = MultiChartsBarParser.Parse(File.ReadAllText(Path.Combine(FindRepo(), "src", "AlgoTrader.Infrastructure", "SampleData", "tx-14min-20241104-1114.csv")));
        var compiled = await new PowerLanguageCompiler(new CustomFunctionRegistry())
            .CompileAsync(new PowerLanguageSource("OB", StrategySource("OB.txt"), "OB.txt"));
        Assert.True(compiled.Success, string.Join("; ", compiled.Diagnostics));
        var data = new MultiDataSeries([new DataStream(1, Instrument.TaiwanIndexFutures, Timeframe.Minutes(14), bars, 1)]);
        var report = new BacktestEngine(new MultiDataSynchronizer()).Run(compiled.CreateStrategy!(), data, new BacktestConfig());
        Assert.All(report.Fills, fill => Assert.Equal(fill.Price, Instrument.TaiwanIndexFutures.RoundToTick(fill.Price)));
    }

    [Fact]
    public void Sqlite_repository_imports_multicharts_csv_and_records_ticks()
    {
        var root = Path.Combine(Path.GetTempPath(), "algotrader-sqlite-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var path = Path.Combine(root, "market.db");
        using var bars = new SqliteBarRepository(path);
        using var ticks = new SqliteTickRecorder(path);
        var key = new BarSeriesKey("TX~", "5 min");
        var imported = new MultiChartsCsvImporter().Import(bars, key, """
            <Date>, <Time>, <Open>, <High>, <Low>, <Close>, <Volume>
            2024/10/29,08:50:00,23137,23148,23089,23105,6898
            2024/10/29,08:55:00,23106,23124,23094,23103,2080
            """);
        Assert.Equal(2, imported);
        Assert.Equal(2, bars.Get(key).Count);
        Assert.Equal(23105d, bars.Get(key)[0].Close);

        var stamp = new DateTimeOffset(2024, 10, 29, 8, 50, 1, TimeSpan.FromHours(8));
        ticks.Record(new Tick(stamp, "TX~", 23110, 2));
        Assert.Equal(23110d, Assert.Single(ticks.Query("TX~", stamp.AddMinutes(-1), stamp.AddMinutes(1))).Price);
    }

    [Fact]
    public void Fourteen_minute_bars_are_synthesized_from_finer_bars()
    {
        var start = new DateTimeOffset(2024, 1, 2, 8, 46, 0, TimeSpan.FromHours(8));
        var minutes = Enumerable.Range(0, 14)
            .Select(i => new Bar(start.AddMinutes(i), 100 + i, 101 + i, 99, 100 + i, 1))
            .ToArray();
        var aggregated = new BarAggregator().AggregateMinutes(minutes, 14, new TimeOnly(8, 45));
        var bar = Assert.Single(aggregated);
        Assert.Equal(new DateTimeOffset(2024, 1, 2, 8, 59, 0, TimeSpan.FromHours(8)), bar.Timestamp);
        Assert.Equal(100d, bar.Open);
        Assert.Equal(113d, bar.Close);
        Assert.Equal(14d, bar.Volume);
    }

    [Fact]
    public async Task Pine_ir_imports_without_the_cli_and_places_an_entry()
    {
        const string ir = """
            {
              "format": "pine2py-ir",
              "format_version": 1,
              "version": 5,
              "declaration": {"kind": "strategy", "args": {"title": "MaCross"}},
              "inputs": [],
              "slots": [],
              "functions": [],
              "body": [
                {"node":"If","cond":{"node":"BinOp","op":">","left":{"node":"Builtin","name":"close"},"right":{"node":"Const","value":10,"type":"float"}},
                 "body":[{"node":"ExprStmt","expr":{"node":"Call","kind":"strategy","name":"strategy.entry","args":[{"node":"Const","value":"LE","type":"string"},{"node":"Builtin","name":"strategy.long"}],"kwargs":{},"callsite":1,"meta":{}}}],
                 "orelse":[]}
              ]
            }
            """;
        var importer = new Pine2PyScriptImporter(Options.Create(new Pine2PyOptions()));
        var imported = await importer.ImportIrAsync(ir, "MaCross");
        Assert.True(imported.Success, string.Join("; ", imported.Diagnostics));
        var report = new BacktestEngine(new MultiDataSynchronizer()).Run(
            imported.CreateStrategy!(),
            TestSupport.Series(
                TestSupport.Bar("2024-01-02T09:00:00+08:00", 9, 9, 9, 9),
                TestSupport.Bar("2024-01-02T09:05:00+08:00", 12, 12, 12, 12),
                TestSupport.Bar("2024-01-02T09:10:00+08:00", 13, 13, 13, 13)),
            new BacktestConfig());
        Assert.Contains(report.Fills, fill => fill.SignalName == "LE");

        var missing = await new Pine2PyScriptImporter(Options.Create(new Pine2PyOptions { Command = "pine2py-not-installed" }))
            .ImportAsync(new StrategyImportRequest("demo.pine", "//@version=5\nstrategy(\"x\")\n"));
        Assert.False(missing.Success);
        Assert.Contains(missing.Diagnostics, line => line.Contains("pine2py", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task Array_assignment_and_maxlist_evaluate()
    {
        const string source = """
            array: levels[3](0);
            levels[1] = 10;
            levels[2] = 4;
            vars: top(0);
            top = maxlist(levels[1], levels[2], 7);
            if top = 10 and marketposition = 0 then buy("A") next bar at market;
            """;
        var compiled = await new PowerLanguageCompiler(new CustomFunctionRegistry())
            .CompileAsync(new PowerLanguageSource("Array", source));
        Assert.True(compiled.Success, string.Join("; ", compiled.Diagnostics));
        var report = new BacktestEngine(new MultiDataSynchronizer()).Run(
            compiled.CreateStrategy!(),
            TestSupport.Series(
                TestSupport.Bar("2024-01-02T09:00:00+08:00", 1, 1, 1, 1),
                TestSupport.Bar("2024-01-02T09:05:00+08:00", 2, 2, 2, 2)),
            new BacktestConfig());
        Assert.Equal("A", Assert.Single(report.Fills).SignalName);
    }

    [Fact]
    public async Task Sell_stop_at_prior_close_fills_when_the_next_bar_trades_through_it()
    {
        const string source = """
            if close > 0 then sellshort("S2") next bar at close stop;
            """;
        var compiled = await new PowerLanguageCompiler(new CustomFunctionRegistry()).CompileAsync(new PowerLanguageSource("S", source));
        var report = new BacktestEngine(new MultiDataSynchronizer()).Run(
            compiled.CreateStrategy!(),
            TestSupport.Series(
                TestSupport.Bar("2024-01-02T09:00:00+08:00", 100, 101, 99, 100),
                TestSupport.Bar("2024-01-02T09:05:00+08:00", 100, 100, 90, 95)),
            new BacktestConfig());
        Assert.Equal(100d, Assert.Single(report.Fills).Price);
    }

    [Fact]
    public void Tx_sx_source_contains_the_short_entry_order()
    {
        var program = new PowerLanguageParser(PowerLanguageLexer.Tokenize(StrategySource("TX_SX.txt"))).Parse();
        Assert.True(ContainsShortEntry(program.Statements));

        static bool ContainsShortEntry(IEnumerable<ElStmt> statements)
        {
            foreach (var statement in statements)
            {
                if (statement is OrderStmt order && order.Signal == "S2")
                {
                    return true;
                }

                var nested = statement switch
                {
                    BlockStmt block => block.Body,
                    IfStmt ifStmt => ifStmt.Otherwise is null ? new[] { ifStmt.Then } : new[] { ifStmt.Then, ifStmt.Otherwise },
                    ForStmt loop => new[] { loop.Body },
                    OnceStmt once => new[] { once.Body },
                    _ => Array.Empty<ElStmt>(),
                };
                if (ContainsShortEntry(nested))
                {
                    return true;
                }
            }

            return false;
        }
    }

    [Fact]
    public async Task Full_history_overlap_with_multicharts_trade_list_when_samples_are_present()
    {
        var root = Environment.GetEnvironmentVariable("ALGOTRADER_MC_SAMPLES");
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
        var compiler = new PowerLanguageCompiler(new CustomFunctionRegistry());
        var engine = new BacktestEngine(new MultiDataSynchronizer());
        var lines = new List<string>();
        foreach (var (name, file, barsFile, minutes) in new[]
        {
            ("OB", "OB.txt", "TX~ 14 min.txt", 14),
            ("TX_SX", "TX_SX.txt", "TX~ 5 分鐘.txt", 5),
            ("TX_EKel14", "TX_EKel14.txt", "TX~ 14 分鐘.txt", 14),
        })
        {
            var bars = MultiChartsBarParser.Parse(File.ReadAllText(Path.Combine(root, barsFile)));
            var compiled = await compiler.CompileAsync(new PowerLanguageSource(name, File.ReadAllText(Path.Combine(root, file)), file));
            Assert.True(compiled.Success, string.Join("; ", compiled.Diagnostics));
            var streams = new List<DataStream>
            {
                new(1, Instrument.TaiwanIndexFutures, Timeframe.Minutes(minutes), bars),
            };
            if (name == "TX_EKel14")
            {
                var data2 = MultiChartsBarParser.Parse(File.ReadAllText(Path.Combine(root, "TX~ 56 分鐘.txt")));
                streams.Add(new DataStream(2, Instrument.TaiwanIndexFutures, Timeframe.Minutes(56), data2));
            }

            var report = engine.Run(compiled.CreateStrategy!(), new MultiDataSeries(streams), new BacktestConfig());
            var golden = trades.Where(leg => leg.Strategy == name && leg.Action.StartsWith("Enter", StringComparison.Ordinal)).ToList();
            var matched = golden.Count(leg => report.Trades.Any(trade =>
                trade.EntrySignal == leg.Signal &&
                Math.Abs((trade.EntryTime - leg.Stamp()).TotalMinutes) <= minutes &&
                Math.Abs(trade.EntryPrice - leg.Price) <= 1));
            Assert.All(report.Fills, fill => Assert.Equal(fill.Price, Instrument.TaiwanIndexFutures.RoundToTick(fill.Price)));
            var minimum = name switch
            {
                "TX_SX" => golden.Count,
                "OB" => 34,
                "TX_EKel14" => 39,
                _ => 1,
            };
            Assert.True(matched >= minimum, $"{name} matched {matched} of {golden.Count} MultiCharts entries (engine trades {report.Trades.Count}).");
        }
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

        throw new DirectoryNotFoundException("Repository root was not found.");
    }
}
