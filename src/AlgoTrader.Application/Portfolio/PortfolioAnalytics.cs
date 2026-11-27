using AlgoTrader.Application.Abstractions;
using AlgoTrader.Domain.Backtest;
using AlgoTrader.Domain.Trading;

namespace AlgoTrader.Application.Portfolio;

public sealed record MonthlyPerformanceCell(int Year, int Month, string Strategy, double Profit);

public sealed record PortfolioAnalyticsReport(
    CombinedPortfolioReport Combined,
    IReadOnlyList<string> StrategyNames,
    double[][] Correlation,
    IReadOnlyList<MonthlyPerformanceCell> MonthlyHeatmap);

public static class PortfolioAnalytics
{
    public static PortfolioAnalyticsReport Build(IReadOnlyList<(string Name, BacktestReport Report)> reports, double initialCapital)
    {
        var combined = new PortfolioReportCombiner().Combine(reports, initialCapital);
        var names = reports.Select(report => report.Name).ToArray();
        var months = new SortedSet<(int Year, int Month)>();
        var profit = new Dictionary<(string Strategy, int Year, int Month), double>();
        foreach (var report in reports)
        {
            foreach (var trade in report.Report.Trades)
            {
                var key = (report.Name, trade.ExitTime.Year, trade.ExitTime.Month);
                months.Add((key.Year, key.Month));
                profit[key] = profit.GetValueOrDefault(key) + trade.Profit;
            }
        }

        var monthList = months.ToArray();
        var series = names.Select(name => monthList.Select(month => profit.GetValueOrDefault((name, month.Year, month.Month))).ToArray()).ToArray();
        var correlation = new double[names.Length][];
        for (var i = 0; i < names.Length; i++)
        {
            correlation[i] = new double[names.Length];
            for (var j = 0; j < names.Length; j++)
            {
                correlation[i][j] = i == j ? 1 : Pearson(series[i], series[j]);
            }
        }

        var heatmap = new List<MonthlyPerformanceCell>();
        foreach (var month in monthList)
        {
            foreach (var name in names)
            {
                heatmap.Add(new MonthlyPerformanceCell(month.Year, month.Month, name, profit.GetValueOrDefault((name, month.Year, month.Month))));
            }
        }

        return new PortfolioAnalyticsReport(combined, names, correlation, heatmap);
    }

    public static double Pearson(IReadOnlyList<double> left, IReadOnlyList<double> right)
    {
        if (left.Count != right.Count || left.Count == 0)
        {
            return 0;
        }

        var meanLeft = left.Average();
        var meanRight = right.Average();
        double num = 0;
        double denLeft = 0;
        double denRight = 0;
        for (var i = 0; i < left.Count; i++)
        {
            var a = left[i] - meanLeft;
            var b = right[i] - meanRight;
            num += a * b;
            denLeft += a * a;
            denRight += b * b;
        }

        var den = Math.Sqrt(denLeft * denRight);
        return den <= 1e-12 ? 0 : num / den;
    }
}
