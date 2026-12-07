using AlgoTrader.Application.Abstractions;
using AlgoTrader.Domain.Backtest;
using AlgoTrader.Domain.Trading;
using AlgoTrader.Infrastructure.SampleData;

namespace AlgoTrader.Tests;

public class DefaultBuiltInStrategyTests
{
    [Fact]
    public void Built_in_backtest_stats_on_bundled_sample_are_stable()
    {
        var (trades, net, emaCross, emaExit, trail) = BuiltInBacktestStatsDumper.Snapshot();
        Assert.Equal(2, trades);
        Assert.Equal(emaCross, trades);
        Assert.Equal(0, emaExit);
        Assert.Equal(2, trail);
        Assert.Equal(165_200d, net);
    }
    [Fact]
    public void Catalog_exposes_a_single_runnable_powerlanguage_built_in()
    {
        var catalog = TestSupport.SampleCatalog();
        var charts = catalog.List();
        Assert.Single(charts);
        var chart = Assert.Single(charts, c => c.Id == BuiltInStrategies.DefaultId);
        Assert.Equal("powerlanguage", chart.Engine);
        Assert.Equal("Built-in", chart.Status);
        Assert.True(catalog.CanRun(chart.Id));
        Assert.NotNull(chart.Trades);
        Assert.NotEmpty(chart.Trades!);
        Assert.Contains(chart.Trades!, trade => trade.EntrySignal.Contains("EMA Cross", StringComparison.Ordinal));
    }

    [Fact]
    public void Built_in_backtests_on_one_minute_tx_sample_with_trail_stop_exits()
    {
        var catalog = TestSupport.SampleCatalog();
        var report = catalog.Run(BuiltInStrategies.DefaultId, new BacktestConfig());
        Assert.True(report.TradeCount > 0, $"Expected trades, net {report.NetProfit}");
        Assert.NotEqual(0d, report.ClosedTradeNet);

        var emaCrossEntries = report.Trades.Count(trade =>
            trade.EntrySignal.Contains("EMA Cross", StringComparison.Ordinal));
        Assert.True(emaCrossEntries > 0);

        var trailExits = report.Trades.Count(trade =>
            trade.ExitSignal.Contains("Trail", StringComparison.Ordinal));
        Assert.True(trailExits > 0, "Expected at least one trailing stop exit on the sample session.");

        var emaExitCloses = report.Trades.Count(trade =>
            trade.ExitSignal.Contains("EMA Exit", StringComparison.Ordinal));
        Assert.Contains(
            report.Signals,
            signal => signal.Name.Contains("EMA Exit", StringComparison.Ordinal) || signal.Name.Contains("Trail", StringComparison.Ordinal));

        Assert.True(report.TradeCount >= trailExits);
        Assert.True(emaCrossEntries + emaExitCloses + trailExits > 0);
    }
}