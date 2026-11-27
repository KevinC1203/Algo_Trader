using AlgoTrader.Application.Abstractions;
using AlgoTrader.Domain.Backtest;
using AlgoTrader.Domain.Trading;

namespace AlgoTrader.Application.Portfolio;

public sealed class PortfolioReportCombiner : IPortfolioReportCombiner
{
    public CombinedPortfolioReport Combine(IReadOnlyList<(string Name, BacktestReport Report)> reports, double initialCapital)
    {
        ArgumentNullException.ThrowIfNull(reports);
        if (!double.IsFinite(initialCapital))
        {
            throw new ArgumentOutOfRangeException(nameof(initialCapital));
        }

        var ordered = reports
            .SelectMany(report => report.Report.Trades.Select(trade => (report.Name, Trade: trade)))
            .OrderBy(item => item.Trade.ExitTime)
            .ThenBy(item => item.Name, StringComparer.Ordinal)
            .ToArray();

        var combined = new List<TradeRecord>(ordered.Length);
        var equity = new List<EquityPoint>();
        var running = initialCapital;
        var cumulative = 0d;
        if (ordered.Length > 0)
        {
            equity.Add(new EquityPoint(ordered[0].Trade.EntryTime, initialCapital));
        }

        foreach (var item in ordered)
        {
            cumulative += item.Trade.Profit;
            running += item.Trade.Profit;
            combined.Add(item.Trade with { CumulativeProfit = cumulative });
            equity.Add(new EquityPoint(item.Trade.ExitTime, running));
        }

        var peak = initialCapital;
        var drawdown = 0d;
        foreach (var point in equity)
        {
            peak = Math.Max(peak, point.Equity);
            drawdown = Math.Max(drawdown, peak - point.Equity);
        }

        return new CombinedPortfolioReport(
            reports.Select(r => r.Name).ToArray(),
            combined,
            combined.Sum(t => t.Profit),
            equity,
            drawdown,
            initialCapital + combined.Sum(t => t.Profit));
    }
}
