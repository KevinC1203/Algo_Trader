using AlgoTrader.Application.Abstractions;
using AlgoTrader.Application.Execution;
using AlgoTrader.Domain.Market;
using AlgoTrader.Domain.Trading;

namespace AlgoTrader.Application.Optimization;

public sealed record PlateauReport(bool Stable, double WorstNeighborRatio, ResearchTrial Best);

public sealed record MonteCarloReport(int Paths, double MedianDrawdown, double Percentile5Drawdown, double Percentile95Drawdown);

public sealed record CostStressPoint(string Name, double NetProfit, double ExtraCost);

public static class Robustness
{
    public static PlateauReport CheckPlateau(IReadOnlyList<ResearchTrial> trials, double relativeBand)
    {
        var best = trials.OrderByDescending(trial => trial.Score).First();
        var floor = best.Score - (Math.Abs(best.Score) * relativeBand);
        var worst = 1d;
        foreach (var key in best.Parameters.Keys)
        {
            var value = best.Parameters[key];
            var neighbors = trials.Where(trial =>
                trial.Parameters.Keys.All(other => other == key || Math.Abs(trial.Parameters[other] - best.Parameters[other]) <= 1e-9)
                && Math.Abs(trial.Parameters[key] - value) > 1e-9).ToArray();
            var adjacent = neighbors
                .OrderBy(trial => Math.Abs(trial.Parameters[key] - value))
                .Take(2)
                .ToArray();
            foreach (var neighbor in adjacent)
            {
                var ratio = Math.Abs(best.Score) <= 1e-9 ? 1 : neighbor.Score / best.Score;
                worst = Math.Min(worst, ratio);
                if (neighbor.Score + 1e-9 < floor)
                {
                    return new PlateauReport(false, worst, best);
                }
            }
        }

        return new PlateauReport(true, worst, best);
    }

    public static MonteCarloReport ShuffleTrades(IReadOnlyList<TradeRecord> trades, double initialCapital, int paths, int seed)
    {
        if (paths < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(paths));
        }

        var rng = new Random(seed);
        var drawdowns = new double[paths];
        var profits = trades.Select(trade => trade.Profit).ToArray();
        for (var path = 0; path < paths; path++)
        {
            Shuffle(profits, rng);
            drawdowns[path] = Drawdown(profits, initialCapital);
        }

        Array.Sort(drawdowns);
        return new MonteCarloReport(
            paths,
            Percentile(drawdowns, 0.50),
            Percentile(drawdowns, 0.05),
            Percentile(drawdowns, 0.95));
    }

    public static IReadOnlyList<CostStressPoint> StressCosts(
        IReadOnlyList<TradeRecord> trades,
        Instrument instrument,
        CostSchedule baseline,
        IReadOnlyList<(string Name, CostSchedule Schedule)> scenarios)
    {
        var points = new List<CostStressPoint>();
        foreach (var scenario in scenarios)
        {
            var extra = 0d;
            foreach (var trade in trades)
            {
                var baseCost = SidePair(baseline, trade, instrument);
                var stressed = SidePair(scenario.Schedule, trade, instrument);
                var slipPoints = Math.Max(0, scenario.Schedule.SlippagePoints - baseline.SlippagePoints);
                var slipCurrency = slipPoints * 2d * instrument.PointValue * trade.Quantity;
                extra += (stressed - baseCost) + slipCurrency;
            }

            points.Add(new CostStressPoint(scenario.Name, trades.Sum(trade => trade.Profit) - extra, extra));
        }

        return points;
    }

    private static double SidePair(CostSchedule schedule, TradeRecord trade, Instrument instrument) =>
        schedule.SideTotal(trade.EntryPrice, instrument.PointValue, trade.Quantity)
        + schedule.SideTotal(trade.ExitPrice, instrument.PointValue, trade.Quantity);

    private static void Shuffle(double[] values, Random rng)
    {
        for (var i = values.Length - 1; i > 0; i--)
        {
            var swap = rng.Next(i + 1);
            (values[i], values[swap]) = (values[swap], values[i]);
        }
    }

    private static double Drawdown(IReadOnlyList<double> profits, double initial)
    {
        var equity = initial;
        var peak = initial;
        var max = 0d;
        foreach (var profit in profits)
        {
            equity += profit;
            peak = Math.Max(peak, equity);
            max = Math.Max(max, peak - equity);
        }

        return max;
    }

    private static double Percentile(double[] sorted, double fraction)
    {
        if (sorted.Length == 1)
        {
            return sorted[0];
        }

        var index = fraction * (sorted.Length - 1);
        var lower = (int)Math.Floor(index);
        var upper = (int)Math.Ceiling(index);
        if (lower == upper)
        {
            return sorted[lower];
        }

        var weight = index - lower;
        return (sorted[lower] * (1 - weight)) + (sorted[upper] * weight);
    }
}
