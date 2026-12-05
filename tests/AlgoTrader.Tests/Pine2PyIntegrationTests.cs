using AlgoTrader.Application.Abstractions;
using AlgoTrader.Application.PowerLanguage;
using AlgoTrader.Domain.Backtest;
using AlgoTrader.Domain.Market;
using AlgoTrader.Infrastructure.PineScript;
using Microsoft.Extensions.Options;

namespace AlgoTrader.Tests;

public class Pine2PyIntegrationTests
{
    private const string Study = """
        //@version=5
        strategy("Tiny", overlay=true)
        if bar_index == 2
            strategy.entry("L", strategy.long)
        if bar_index == 6
            strategy.close("L")
        """;

    [Fact]
    public async Task Backtest_and_live_replay_run_when_pine2py_is_installed()
    {
        var options = new Pine2PyOptions();
        if (!Pine2PyCli.IsAvailable(options))
        {
            return;
        }

        var importer = new Pine2PyScriptImporter(Options.Create(options));
        var imported = await importer.ImportAsync(new StrategyImportRequest("tiny.pine", Study));
        Assert.True(imported.Success, string.Join("; ", imported.Diagnostics));
        var create = imported.CreateStrategy ?? throw new InvalidOperationException("Import did not return a strategy.");
        var strategy = Assert.IsType<Pine2PyHostedStrategy>(create());
        var bars = Bars();
        var data = new MultiDataSeries([new DataStream(1, Instrument.TaiwanIndexFutures, Timeframe.Minutes(1), bars)]);
        Assert.True(strategy.TryRun(data, new BacktestConfig(), out var report));
        Assert.NotEmpty(report.Trades);
        Assert.All(report.Trades, trade => Assert.False(double.IsNaN(trade.Profit)));

        var directory = Path.Combine(Path.GetTempPath(), "algotrader-pine-live-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var source = Path.Combine(directory, "tiny.pine");
            var csv = Path.Combine(directory, "bars.csv");
            var output = Path.Combine(directory, "live.jsonl");
            await File.WriteAllTextAsync(source, Study);
            await File.WriteAllTextAsync(csv, Pine2PyHostedStrategy.BarsCsv(bars));
            var (code, _, error) = Pine2PyCli.Run(options,
            [
                "live-replay", source,
                "--data", csv,
                "--output", output,
                "--mode", "BarClose",
                "--stop-mode", "Local",
                "--timezone", "Asia/Taipei",
                "--timeframe", "1",
                "--symbol", "TX~",
                "--stream",
            ]);
            Assert.True(code == 0, error);
            var text = await File.ReadAllTextAsync(output);
            Assert.Contains("\"kind\":\"order\"", text, StringComparison.Ordinal);
        }
        finally
        {
            try
            {
                Directory.Delete(directory, recursive: true);
            }
            catch (IOException)
            {
            }
        }
    }

    private static IReadOnlyList<Bar> Bars()
    {
        var start = new DateTimeOffset(2024, 10, 29, 9, 0, 0, TimeSpan.FromHours(8));
        var bars = new List<Bar>();
        for (var i = 0; i < 10; i++)
        {
            var price = 100d + i;
            bars.Add(new Bar(start.AddMinutes(i), price, price + 1, price - 1, price + 0.5, 1));
        }

        return bars;
    }
}
