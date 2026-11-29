using AlgoTrader.Application.Abstractions;
using AlgoTrader.Application.Backtesting;
using AlgoTrader.Application.Execution;
using AlgoTrader.Application.Market;
using AlgoTrader.Application.Optimization;
using AlgoTrader.Domain.Backtest;
using AlgoTrader.Domain.Market;

namespace AlgoTrader.Application.Research;

public sealed record TrialRow(IReadOnlyDictionary<string, double> Parameters, double NetProfit, double MaxDrawdown, double Score, int TradeCount);

public sealed record HeatCell(double X, double Y, double Score);

public sealed record Heatmap(string? XName, string? YName, IReadOnlyList<HeatCell> Cells);

public sealed record StressRow(string Name, double NetProfit, double ExtraCost);

public sealed record MonteCarloSummary(int Paths, double MedianDrawdown, double Percentile5, double Percentile95);

public sealed record WalkForwardRow(int Index, double InSampleNet, double OutSampleNet, IReadOnlyDictionary<string, double> Parameters);

public sealed record StudyOptimizationResult(
    int Combinations,
    double ElapsedMilliseconds,
    string Objective,
    TrialRow? Best,
    IReadOnlyList<TrialRow> Trials,
    Heatmap Heatmap,
    IReadOnlyList<WalkForwardRow> WalkForward,
    double? WalkForwardEfficiency,
    double? Consistency,
    IReadOnlyList<EquityPoint> StitchedEquity,
    MonteCarloSummary? MonteCarlo,
    IReadOnlyList<StressRow> Stress);

public sealed class StudyOptimizer
{
    public StudyOptimizationResult Run(
        Func<IReadOnlyDictionary<string, double>, IStrategy> strategyFactory,
        MultiDataSeries data,
        BacktestConfig config,
        IReadOnlyList<InputSpec> inputs,
        string method,
        string objectiveName,
        int population,
        int generations,
        int seed,
        bool walkForward,
        string walkStyle,
        int inSampleMonths,
        int outSampleMonths,
        int stepMonths,
        int monteCarloPaths,
        IReadOnlyList<double> stressMultipliers,
        IProgress<int>? progress,
        CancellationToken cancellationToken)
    {
        config.EnsureValid();
        var grid = InputGrid.ToGrid(inputs);
        var combinations = InputGrid.Count(inputs);
        if (!Enum.TryParse<OptimizationObjective>(objectiveName, ignoreCase: true, out var objective))
        {
            throw new ArgumentException($"Unknown objective '{objectiveName}'.");
        }

        if (monteCarloPaths < 0 || monteCarloPaths > 5_000)
        {
            throw new ArgumentException("Monte Carlo paths must be between 0 and 5000.");
        }

        var clock = System.Diagnostics.Stopwatch.StartNew();
        List<TrialRow> trials;
        if (string.Equals(method, "genetic", StringComparison.OrdinalIgnoreCase))
        {
            if (population < 2 || generations < 1)
            {
                throw new ArgumentException("Genetic search needs a population of at least 2 and at least one generation.");
            }

            var bestMap = GeneticSearch.Run(
                grid,
                parameters => Score(RunReport(strategyFactory(parameters), data, config), objective),
                population,
                generations,
                seed);
            progress?.Report(1);
            trials = [ToRow(bestMap, RunReport(strategyFactory(bestMap), data, config), objective)];
        }
        else if (string.Equals(method, "grid", StringComparison.OrdinalIgnoreCase))
        {
            trials = RunGrid(strategyFactory, data, config, Expand(grid), objective, progress, cancellationToken);
        }
        else
        {
            throw new ArgumentException($"Unknown method '{method}'.");
        }

        clock.Stop();
        var best = trials.OrderByDescending(row => row.Score).ThenBy(row => ResearchTrials.Canonical(row.Parameters), StringComparer.Ordinal).FirstOrDefault();
        var walkRows = new List<WalkForwardRow>();
        double? wfe = null;
        double? consistency = null;
        var stitched = new List<EquityPoint>();
        if (walkForward)
        {
            if (inSampleMonths < 1 || outSampleMonths < 1 || stepMonths < 1)
            {
                throw new ArgumentException("Walk-forward months must be at least 1.");
            }

            if (!Enum.TryParse<WalkForwardStyle>(walkStyle, ignoreCase: true, out var style))
            {
                throw new ArgumentException($"Unknown walk-forward style '{walkStyle}'.");
            }

            var windows = WalkForwardCalendar.Slice(
                data.Primary.Bars.Select(bar => bar.Timestamp).ToArray(),
                inSampleMonths,
                outSampleMonths,
                stepMonths,
                style);
            double isNet = 0;
            double isBars = 0;
            double oosNet = 0;
            double oosBars = 0;
            var positive = 0;
            var equity = config.InitialCapital;
            for (var i = 0; i < windows.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var window = windows[i];
                var sample = GridParameterOptimizer.Slice(data, window.InSampleStart, window.InSampleEnd);
                var sampleTrials = RunGrid(strategyFactory, sample, config, Expand(grid), objective, null, cancellationToken);
                var chosen = ResearchTrials.SelectPlateauCenter(sampleTrials.Select(ToTrial).ToArray(), 0);
                var outSample = GridParameterOptimizer.Slice(data, window.OutSampleStart, window.OutSampleEnd);
                var outReport = RunReport(strategyFactory(chosen.Parameters), outSample, config);
                var inReport = RunReport(strategyFactory(chosen.Parameters), sample, config);
                walkRows.Add(new WalkForwardRow(i, inReport.NetProfit, outReport.NetProfit, chosen.Parameters));
                isNet += inReport.NetProfit;
                isBars += sample.Primary.Bars.Count;
                oosNet += outReport.NetProfit;
                oosBars += outSample.Primary.Bars.Count;
                if (outReport.NetProfit > 0)
                {
                    positive++;
                }

                foreach (var trade in outReport.Trades)
                {
                    equity += trade.Profit;
                    stitched.Add(new EquityPoint(trade.ExitTime, equity));
                }
            }

            wfe = isBars > 0 && oosBars > 0 && Math.Abs(isNet) > 1e-9 ? (oosNet / oosBars) / (isNet / isBars) : null;
            consistency = windows.Count == 0 ? 0 : (double)positive / windows.Count;
        }

        MonteCarloSummary? monteCarlo = null;
        var stress = new List<StressRow>();
        if (best is not null && (monteCarloPaths > 0 || stressMultipliers.Count > 0))
        {
            var report = RunReport(strategyFactory(best.Parameters), data, config);
            if (monteCarloPaths > 0)
            {
                var mc = Robustness.ShuffleTrades(report.Trades, config.InitialCapital, monteCarloPaths, seed);
                monteCarlo = new MonteCarloSummary(mc.Paths, mc.MedianDrawdown, mc.Percentile5Drawdown, mc.Percentile95Drawdown);
            }

            if (stressMultipliers.Count > 0)
            {
                var baseline = new CostSchedule(config.CommissionPerContractPerSide, config.TransactionTaxRate, config.SlippagePoints);
                var scenarios = stressMultipliers.Select(factor =>
                {
                    if (factor <= 0 || !double.IsFinite(factor))
                    {
                        throw new ArgumentException("Stress multipliers must be positive.");
                    }

                    return ($"{factor:0.##}x", new CostSchedule(
                        config.CommissionPerContractPerSide * factor,
                        config.TransactionTaxRate * factor,
                        config.SlippagePoints * factor));
                }).ToArray();
                stress.AddRange(Robustness.StressCosts(report.Trades, data.Primary.Instrument, baseline, scenarios)
                    .Select(point => new StressRow(point.Name, point.NetProfit, point.ExtraCost)));
            }
        }

        return new StudyOptimizationResult(
            combinations,
            clock.Elapsed.TotalMilliseconds,
            objective.ToString(),
            best,
            trials,
            BuildHeatmap(trials),
            walkRows,
            wfe,
            consistency,
            stitched,
            monteCarlo,
            stress);
    }

    private static List<TrialRow> RunGrid(
        Func<IReadOnlyDictionary<string, double>, IStrategy> strategyFactory,
        MultiDataSeries data,
        BacktestConfig config,
        IReadOnlyList<IReadOnlyDictionary<string, double>> combinations,
        OptimizationObjective objective,
        IProgress<int>? progress,
        CancellationToken cancellationToken)
    {
        var trials = new TrialRow[combinations.Count];
        var completed = 0;
        Parallel.For(
            0,
            combinations.Count,
            new ParallelOptions { CancellationToken = cancellationToken, MaxDegreeOfParallelism = Environment.ProcessorCount },
            () => new BacktestEngine(new MultiDataSynchronizer()),
            (index, _, engine) =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                var report = engine.Run(strategyFactory(combinations[index]), data, config);
                trials[index] = ToRow(combinations[index], report, objective);
                var done = Interlocked.Increment(ref completed);
                if (done == combinations.Count || done % 5 == 0)
                {
                    progress?.Report(done);
                }

                return engine;
            },
            _ => { });
        return trials.ToList();
    }

    private static BacktestReport RunReport(IStrategy strategy, MultiDataSeries data, BacktestConfig config) =>
        new BacktestEngine(new MultiDataSynchronizer()).Run(strategy, data, config);

    private static double Score(BacktestReport report, OptimizationObjective objective) =>
        OptimizationScore.Of(report.NetProfit, report.MaxDrawdown, objective);

    private static TrialRow ToRow(IReadOnlyDictionary<string, double> parameters, BacktestReport report, OptimizationObjective objective) =>
        new(parameters, report.NetProfit, report.MaxDrawdown, Score(report, objective), report.TradeCount);

    private static ResearchTrial ToTrial(TrialRow row) =>
        new(row.Parameters, row.NetProfit, row.MaxDrawdown, row.Score, row.TradeCount);

    private static Heatmap BuildHeatmap(IReadOnlyList<TrialRow> trials)
    {
        if (trials.Count == 0)
        {
            return new Heatmap(null, null, []);
        }

        var names = trials[0].Parameters.Keys.OrderBy(name => name, StringComparer.Ordinal).ToArray();
        var xName = names.Length > 0 ? names[0] : null;
        var yName = names.Length > 1 ? names[1] : null;
        var cells = trials.Select(trial => new HeatCell(
            xName is null ? 0 : trial.Parameters[xName],
            yName is null ? 0 : trial.Parameters[yName],
            trial.Score)).ToArray();
        return new Heatmap(xName, yName, cells);
    }

    private static List<IReadOnlyDictionary<string, double>> Expand(IReadOnlyDictionary<string, IReadOnlyList<double>> grid)
    {
        List<IReadOnlyDictionary<string, double>> results = [new Dictionary<string, double>()];
        foreach (var key in grid.Keys.OrderBy(name => name, StringComparer.Ordinal))
        {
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
