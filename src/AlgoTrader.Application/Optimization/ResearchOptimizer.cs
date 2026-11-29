using System.Diagnostics;
using System.Globalization;
using AlgoTrader.Application.Abstractions;
using AlgoTrader.Application.Backtesting;
using AlgoTrader.Domain.Backtest;
using AlgoTrader.Domain.Market;

namespace AlgoTrader.Application.Optimization;

public enum OptimizationObjective
{
    NetProfit,
    NetProfitOverDrawdown,
}

public enum WalkForwardStyle
{
    Rolling,
    Anchored,
}

public sealed record CalendarWalkWindow(
    int InSampleStart,
    int InSampleEnd,
    int OutSampleStart,
    int OutSampleEnd,
    DateTimeOffset InSampleFrom,
    DateTimeOffset OutSampleFrom,
    DateTimeOffset OutSampleTo);

public sealed record WalkForwardWindowReport(
    CalendarWalkWindow Window,
    IReadOnlyDictionary<string, double> Parameters,
    double InSampleScore,
    double InSampleNetProfit,
    double OutSampleNetProfit,
    int InSampleBars,
    int OutSampleBars,
    BacktestReport OutOfSample);

public sealed record WalkForwardStudy(
    WalkForwardStyle Style,
    OptimizationObjective Objective,
    IReadOnlyList<WalkForwardWindowReport> Windows,
    IReadOnlyList<EquityPoint> StitchedOutOfSampleEquity,
    double? WalkForwardEfficiency,
    double Consistency,
    IReadOnlyList<ParameterHeatCell> Heatmap);

public sealed record ParameterHeatCell(int WindowIndex, string Parameter, double Value);

public sealed record OptimizationBenchmark(
    int Combinations,
    TimeSpan Elapsed,
    ResearchTrial? Best,
    IReadOnlyList<ResearchTrial> Trials);

public static class OptimizationScore
{
    public static double Of(double netProfit, double maxDrawdown, OptimizationObjective objective)
    {
        if (objective == OptimizationObjective.NetProfit)
        {
            return netProfit;
        }

        return maxDrawdown <= 1e-9 ? netProfit : netProfit / maxDrawdown;
    }
}

public static class WalkForwardCalendar
{
    public static IReadOnlyList<CalendarWalkWindow> Slice(
        IReadOnlyList<DateTimeOffset> times,
        int inSampleMonths,
        int outSampleMonths,
        int stepMonths,
        WalkForwardStyle style)
    {
        if (times.Count == 0)
        {
            return [];
        }

        if (inSampleMonths < 1 || outSampleMonths < 1 || stepMonths < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(inSampleMonths));
        }

        var origin = new DateTimeOffset(times[0].Year, times[0].Month, 1, 0, 0, 0, times[0].Offset);
        var windows = new List<CalendarWalkWindow>();
        for (var step = 0; ; step++)
        {
            var isStart = style == WalkForwardStyle.Anchored
                ? origin
                : origin.AddMonths(step * stepMonths);
            var isEnd = origin.AddMonths((style == WalkForwardStyle.Anchored ? step * stepMonths : step * stepMonths) + inSampleMonths);
            if (style == WalkForwardStyle.Anchored)
            {
                isEnd = origin.AddMonths(inSampleMonths + (step * stepMonths));
            }

            var oosEnd = isEnd.AddMonths(outSampleMonths);
            var isFrom = IndexAtOrAfter(times, isStart);
            var isTo = IndexAtOrAfter(times, isEnd);
            var oosTo = IndexAtOrAfter(times, oosEnd);
            if (isFrom < 0 || isTo <= isFrom || oosTo <= isTo)
            {
                break;
            }

            windows.Add(new CalendarWalkWindow(
                isFrom,
                isTo,
                isTo,
                oosTo,
                times[isFrom],
                times[isTo],
                times[oosTo - 1]));
            if (oosTo >= times.Count && IndexAtOrAfter(times, oosEnd.AddMonths(stepMonths)) < 0)
            {
                break;
            }

            if (step > 10_000)
            {
                break;
            }
        }

        return windows;
    }

    private static int IndexAtOrAfter(IReadOnlyList<DateTimeOffset> times, DateTimeOffset instant)
    {
        for (var i = 0; i < times.Count; i++)
        {
            if (times[i] >= instant)
            {
                return i;
            }
        }

        return times[^1] < instant ? -1 : times.Count;
    }
}

public static class GeneticSearch
{
    public static IReadOnlyDictionary<string, double> Run(
        IReadOnlyDictionary<string, IReadOnlyList<double>> grid,
        Func<IReadOnlyDictionary<string, double>, double> fitness,
        int population,
        int generations,
        int seed)
    {
        if (population < 2 || generations < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(population));
        }

        var keys = grid.Keys.OrderBy(key => key, StringComparer.Ordinal).ToArray();
        var rng = new Random(seed);
        var people = new int[population][];
        for (var i = 0; i < population; i++)
        {
            people[i] = RandomGenes(keys, grid, rng);
        }

        var scores = new double[population];
        for (var generation = 0; generation < generations; generation++)
        {
            for (var i = 0; i < population; i++)
            {
                scores[i] = fitness(GenesToMap(keys, grid, people[i]));
            }

            var elite = 0;
            for (var i = 1; i < population; i++)
            {
                if (scores[i] > scores[elite])
                {
                    elite = i;
                }
            }

            var next = new int[population][];
            next[0] = (int[])people[elite].Clone();
            for (var i = 1; i < population; i++)
            {
                var left = Tournament(scores, rng);
                var right = Tournament(scores, rng);
                var child = new int[keys.Length];
                for (var gene = 0; gene < keys.Length; gene++)
                {
                    child[gene] = rng.Next(2) == 0 ? people[left][gene] : people[right][gene];
                }

                if (rng.NextDouble() < 0.25 && keys.Length > 0)
                {
                    var gene = rng.Next(keys.Length);
                    child[gene] = rng.Next(grid[keys[gene]].Count);
                }

                next[i] = child;
            }

            people = next;
        }

        var bestIndex = 0;
        var bestScore = double.NegativeInfinity;
        IReadOnlyDictionary<string, double>? best = null;
        for (var i = 0; i < population; i++)
        {
            var map = GenesToMap(keys, grid, people[i]);
            var score = fitness(map);
            if (score > bestScore)
            {
                bestScore = score;
                bestIndex = i;
                best = map;
            }
        }

        _ = bestIndex;
        return best ?? GenesToMap(keys, grid, people[0]);
    }

    private static int Tournament(double[] scores, Random rng)
    {
        var best = rng.Next(scores.Length);
        for (var i = 0; i < 2; i++)
        {
            var candidate = rng.Next(scores.Length);
            if (scores[candidate] > scores[best])
            {
                best = candidate;
            }
        }

        return best;
    }

    private static int[] RandomGenes(string[] keys, IReadOnlyDictionary<string, IReadOnlyList<double>> grid, Random rng)
    {
        var genes = new int[keys.Length];
        for (var i = 0; i < keys.Length; i++)
        {
            genes[i] = rng.Next(grid[keys[i]].Count);
        }

        return genes;
    }

    private static Dictionary<string, double> GenesToMap(string[] keys, IReadOnlyDictionary<string, IReadOnlyList<double>> grid, int[] genes)
    {
        var map = new Dictionary<string, double>(keys.Length, StringComparer.Ordinal);
        for (var i = 0; i < keys.Length; i++)
        {
            map[keys[i]] = grid[keys[i]][genes[i]];
        }

        return map;
    }
}

public static class ResearchTrials
{
    public static ResearchTrial SelectPlateauCenter(IReadOnlyList<ResearchTrial> trials, double relativeBand)
    {
        if (trials.Count == 0)
        {
            throw new ArgumentException("No trials.", nameof(trials));
        }

        var best = trials.Max(trial => trial.Score);
        var span = Math.Max(Math.Abs(best) * relativeBand, 0);
        var plateau = trials.Where(trial => trial.Score + 1e-9 >= best - span).ToArray();
        var keys = plateau[0].Parameters.Keys.OrderBy(key => key, StringComparer.Ordinal).ToArray();
        var target = new Dictionary<string, double>(StringComparer.Ordinal);
        foreach (var key in keys)
        {
            var values = plateau.Select(trial => trial.Parameters[key]).OrderBy(value => value).ToArray();
            target[key] = values[values.Length / 2];
        }

        return plateau
            .OrderBy(trial => keys.Sum(key => Math.Abs(trial.Parameters[key] - target[key])))
            .ThenBy(trial => Canonical(trial.Parameters), StringComparer.Ordinal)
            .First();
    }

    public static string Canonical(IReadOnlyDictionary<string, double> parameters) =>
        string.Join("|", parameters.OrderBy(pair => pair.Key, StringComparer.Ordinal)
            .Select(pair => pair.Key + "=" + pair.Value.ToString("R", CultureInfo.InvariantCulture)));

    public static IReadOnlyDictionary<string, double> Parse(string text)
    {
        var map = new Dictionary<string, double>(StringComparer.Ordinal);
        if (string.IsNullOrEmpty(text))
        {
            return map;
        }

        foreach (var part in text.Split('|', StringSplitOptions.RemoveEmptyEntries))
        {
            var split = part.Split('=', 2);
            map[split[0]] = double.Parse(split[1], CultureInfo.InvariantCulture);
        }

        return map;
    }
}

/// <summary>
/// Grid search and walk-forward over <see cref="EventBacktestEngine"/>.
/// Each parallel iteration owns its engine. Trial rows can stream into <see cref="IOptimizationResultWriter"/>.
/// </summary>
public sealed class ResearchOptimizer
{
    public OptimizationBenchmark OptimizeGrid(
        Func<IReadOnlyDictionary<string, double>, IStrategy> strategyFactory,
        MultiDataSeries data,
        ResearchConfig config,
        IReadOnlyDictionary<string, IReadOnlyList<double>> grid,
        OptimizationObjective objective,
        IOptimizationResultWriter? sink = null,
        CancellationToken cancellationToken = default)
    {
        var combinations = Expand(grid);
        var trials = new ResearchTrial[combinations.Count];
        var clock = Stopwatch.StartNew();
        Parallel.For(
            0,
            combinations.Count,
            new ParallelOptions { CancellationToken = cancellationToken, MaxDegreeOfParallelism = Environment.ProcessorCount },
            () => new EventBacktestEngine(),
            (index, _, engine) =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                trials[index] = Evaluate(engine, strategyFactory, combinations[index], data, config, objective);
                sink?.Append(trials[index]);
                return engine;
            },
            _ => { });
        clock.Stop();
        var best = trials.OrderByDescending(trial => trial.Score).ThenBy(trial => ResearchTrials.Canonical(trial.Parameters), StringComparer.Ordinal).FirstOrDefault();
        return new OptimizationBenchmark(combinations.Count, clock.Elapsed, best, trials);
    }

    public IReadOnlyDictionary<string, double> OptimizeGenetic(
        Func<IReadOnlyDictionary<string, double>, IStrategy> strategyFactory,
        MultiDataSeries data,
        ResearchConfig config,
        IReadOnlyDictionary<string, IReadOnlyList<double>> grid,
        OptimizationObjective objective,
        int population,
        int generations,
        int seed)
    {
        var engine = new EventBacktestEngine();
        return GeneticSearch.Run(
            grid,
            parameters => Evaluate(engine, strategyFactory, parameters, data, config, objective).Score,
            population,
            generations,
            seed);
    }

    public WalkForwardStudy WalkForward(
        Func<IReadOnlyDictionary<string, double>, IStrategy> strategyFactory,
        MultiDataSeries data,
        ResearchConfig config,
        IReadOnlyDictionary<string, IReadOnlyList<double>> grid,
        OptimizationObjective objective,
        int inSampleMonths,
        int outSampleMonths,
        int stepMonths,
        WalkForwardStyle style,
        double plateauBand = 0)
    {
        var windows = WalkForwardCalendar.Slice(
            data.Primary.Bars.Select(bar => bar.Timestamp).ToArray(),
            inSampleMonths,
            outSampleMonths,
            stepMonths,
            style);
        var reports = new List<WalkForwardWindowReport>();
        var stitched = new List<EquityPoint>();
        var equity = config.InitialCapital;
        double isPerBar = 0;
        double isBars = 0;
        double oosPerBar = 0;
        double oosBars = 0;
        var positive = 0;
        foreach (var window in windows)
        {
            var inSample = GridParameterOptimizer.Slice(data, window.InSampleStart, window.InSampleEnd);
            var optimized = OptimizeGrid(strategyFactory, inSample, config, grid, objective);
            var chosen = ResearchTrials.SelectPlateauCenter(optimized.Trials, plateauBand);
            var inReport = new EventBacktestEngine().Run(strategyFactory(chosen.Parameters), inSample, config);
            var outSample = GridParameterOptimizer.Slice(data, window.OutSampleStart, window.OutSampleEnd);
            var outReport = new EventBacktestEngine().Run(strategyFactory(chosen.Parameters), outSample, config);
            reports.Add(new WalkForwardWindowReport(
                window,
                chosen.Parameters,
                chosen.Score,
                inReport.Report.NetProfit,
                outReport.Report.NetProfit,
                inSample.Primary.Bars.Count,
                outSample.Primary.Bars.Count,
                outReport.Report));
            isPerBar += inReport.Report.NetProfit;
            isBars += inSample.Primary.Bars.Count;
            oosPerBar += outReport.Report.NetProfit;
            oosBars += outSample.Primary.Bars.Count;
            if (outReport.Report.NetProfit > 0)
            {
                positive++;
            }

            foreach (var trade in outReport.Report.Trades)
            {
                equity += trade.Profit;
                stitched.Add(new EquityPoint(trade.ExitTime, equity));
            }
        }

        double? wfe = isBars > 0 && oosBars > 0 && Math.Abs(isPerBar) > 1e-9
            ? (oosPerBar / oosBars) / (isPerBar / isBars)
            : null;
        var heat = reports.SelectMany((report, index) => report.Parameters.Select(pair =>
            new ParameterHeatCell(index, pair.Key, pair.Value))).ToArray();
        var consistency = reports.Count == 0 ? 0 : (double)positive / reports.Count;
        return new WalkForwardStudy(style, objective, reports, stitched, wfe, consistency, heat);
    }

    private static ResearchTrial Evaluate(
        EventBacktestEngine engine,
        Func<IReadOnlyDictionary<string, double>, IStrategy> strategyFactory,
        IReadOnlyDictionary<string, double> parameters,
        MultiDataSeries data,
        ResearchConfig config,
        OptimizationObjective objective)
    {
        var report = engine.Run(strategyFactory(parameters), data, config).Report;
        return new ResearchTrial(
            parameters,
            report.NetProfit,
            report.MaxDrawdown,
            OptimizationScore.Of(report.NetProfit, report.MaxDrawdown, objective),
            report.TradeCount);
    }

    private static List<IReadOnlyDictionary<string, double>> Expand(IReadOnlyDictionary<string, IReadOnlyList<double>> grid)
    {
        List<IReadOnlyDictionary<string, double>> results = [new Dictionary<string, double>()];
        foreach (var key in grid.Keys.OrderBy(name => name, StringComparer.Ordinal))
        {
            if (grid[key].Count == 0)
            {
                throw new ArgumentException($"Parameter '{key}' has no values.");
            }

            var next = new List<IReadOnlyDictionary<string, double>>();
            foreach (var partial in results)
            {
                foreach (var value in grid[key])
                {
                    next.Add(new Dictionary<string, double>(partial) { [key] = value });
                }
            }

            results = next;
        }

        return results;
    }
}
