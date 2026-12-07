using AlgoTrader.Domain.Backtest;
using AlgoTrader.Infrastructure.SampleData;

namespace AlgoTrader.Tests;

internal static class BuiltInBacktestStatsDumper
{
    public static (int Trades, double Net, int EmaCrossEntries, int EmaExit, int TrailExit) Snapshot()
    {
        var report = TestSupport.SampleCatalog().Run(BuiltInStrategies.DefaultId, new BacktestConfig());
        var emaCross = report.Trades.Count(t => t.EntrySignal.Contains("EMA Cross", StringComparison.Ordinal));
        var emaExit = report.Trades.Count(t => t.ExitSignal.Contains("EMA Exit", StringComparison.Ordinal));
        var trail = report.Trades.Count(t => t.ExitSignal.Contains("Trail", StringComparison.Ordinal));
        return (report.TradeCount, report.NetProfit, emaCross, emaExit, trail);
    }
}