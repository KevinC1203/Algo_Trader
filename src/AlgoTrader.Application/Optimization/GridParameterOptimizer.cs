using AlgoTrader.Application.Abstractions;
using AlgoTrader.Domain.Backtest;
using AlgoTrader.Domain.Market;

namespace AlgoTrader.Application.Optimization;

/// <summary>
/// Deterministic grid search. Trials run in parallel; the winner is the highest net profit,
/// with a stable tie-break so 10k-style sweeps stay reproducible. Walk-forward reuses the same grid
/// on each in-sample window and replays the winner out of sample.
/// </summary>
public sealed class GridParameterOptimizer : IParameterOptimizer
{
    private readonly IBacktestEngine _engine;

    public GridParameterOptimizer(IBacktestEngine engine)
    {
        _engine = engine;
    }

    public async Task<OptimizationResult> OptimizeAsync(OptimizationRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var combinations = Expand(request.Grid);
        var trials = new OptimizationTrial[combinations.Count];
        await Parallel.ForEachAsync(
            Enumerable.Range(0, combinations.Count),
            new ParallelOptions { CancellationToken = cancellationToken, MaxDegreeOfParallelism = Environment.ProcessorCount },
            (index, token) =>
            {
                token.ThrowIfCancellationRequested();
                var parameters = combinations[index];
                var report = _engine.Run(request.StrategyFactory(parameters), request.Data, request.Config);
                trials[index] = new OptimizationTrial(parameters, report.NetProfit, report.TradeCount);
                return ValueTask.CompletedTask;
            });

        var ordered = trials
            .OrderByDescending(t => t.NetProfit)
            .ThenBy(t => string.Join("|", t.Parameters.OrderBy(p => p.Key).Select(p => $"{p.Key}={p.Value:R}")), StringComparer.Ordinal)
            .ToArray();
        return new OptimizationResult(ordered, ordered.FirstOrDefault());
    }

    public async Task<WalkForwardResult> WalkForwardAsync(WalkForwardRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var slices = new List<WalkForwardSliceResult>();
        foreach (var window in request.Windows)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var inSample = Slice(request.Data, window.InSampleStart, window.InSampleEnd);
            var optimized = await OptimizeAsync(
                new OptimizationRequest(request.StrategyFactory, inSample, request.Config, request.Grid),
                cancellationToken);
            if (optimized.Best is null)
            {
                throw new InvalidOperationException("Walk-forward grid produced no trials.");
            }

            var outSample = Slice(request.Data, window.OutSampleStart, window.OutSampleEnd);
            var report = _engine.Run(request.StrategyFactory(optimized.Best.Parameters), outSample, request.Config);
            slices.Add(new WalkForwardSliceResult(window, optimized.Best.Parameters, report));
        }

        return new WalkForwardResult(slices);
    }

    internal static MultiDataSeries Slice(MultiDataSeries source, int start, int end)
    {
        var primary = source.Primary.Bars;
        if (start < 0 || end > primary.Count || start >= end)
        {
            throw new ArgumentOutOfRangeException(nameof(start), "Walk-forward window is outside Data1.");
        }

        var from = primary[start].Timestamp;
        var to = primary[end - 1].Timestamp;
        var streams = source.Streams.Select(stream =>
        {
            IReadOnlyList<Bar> bars = stream.Index == 1
                ? stream.Bars.Skip(start).Take(end - start).ToArray()
                : stream.Bars.Where(b => b.Timestamp >= from && b.Timestamp <= to).ToArray();
            return stream with { Bars = bars };
        }).ToArray();
        var ticks = source.Ticks.Where(t => t.Timestamp >= from && t.Timestamp <= to).ToArray();
        return new MultiDataSeries(streams, ticks);
    }

    private static List<IReadOnlyDictionary<string, double>> Expand(IReadOnlyDictionary<string, IReadOnlyList<double>> grid)
    {
        List<IReadOnlyDictionary<string, double>> results = [new Dictionary<string, double>()];
        foreach (var key in grid.Keys.OrderBy(k => k, StringComparer.Ordinal))
        {
            var values = grid[key];
            if (values.Count == 0)
            {
                throw new ArgumentException($"Parameter '{key}' has no grid values.");
            }

            var next = new List<IReadOnlyDictionary<string, double>>();
            foreach (var partial in results)
            {
                foreach (var value in values)
                {
                    var copy = new Dictionary<string, double>(partial) { [key] = value };
                    next.Add(copy);
                }
            }

            results = next;
        }

        return results;
    }
}
