using AlgoTrader.Application.Abstractions;
using AlgoTrader.Domain.Sessions;

namespace AlgoTrader.Application.Market;

public sealed record HistorySegment(DateTimeOffset From, DateTimeOffset To, SessionPhase Phase);

public static class HistoryDownloadPlanner
{
    public const int MaxRequestsPerMinute = 60;

    /// <summary>Each broker request must cover strictly less than one year.</summary>
    public static readonly TimeSpan MaxSegmentLength = TimeSpan.FromDays(364);

    public static IReadOnlyList<HistorySegment> Plan(DateTimeOffset from, DateTimeOffset to, TradingSession session)
    {
        var slices = SessionClock.SliceRange(from, to, session);
        var planned = new List<HistorySegment>();
        foreach (var phase in new[] { SessionPhase.Day, SessionPhase.Night })
        {
            HistorySegment? chunk = null;
            foreach (var slice in slices.Where(item => item.Phase == phase).OrderBy(item => item.From))
            {
                if (chunk is null)
                {
                    chunk = new HistorySegment(slice.From, slice.To, phase);
                    continue;
                }

                if (slice.To - chunk.From < MaxSegmentLength)
                {
                    chunk = chunk with { To = slice.To };
                }
                else
                {
                    planned.Add(chunk);
                    chunk = new HistorySegment(slice.From, slice.To, phase);
                }
            }

            if (chunk is not null)
            {
                planned.Add(chunk);
            }
        }

        return planned;
    }
}

public interface IRequestPacer
{
    Task PaceAsync(CancellationToken cancellationToken = default);
}

/// <summary>Allows <see cref="HistoryDownloadPlanner.MaxRequestsPerMinute"/> calls per rolling minute.</summary>
public sealed class MinuteRequestPacer : IRequestPacer
{
    private readonly int _limit;
    private readonly Func<DateTimeOffset> _clock;
    private readonly Func<TimeSpan, CancellationToken, Task> _delay;
    private readonly Queue<DateTimeOffset> _hits = new();
    private readonly Lock _gate = new();

    public MinuteRequestPacer(
        int limit = HistoryDownloadPlanner.MaxRequestsPerMinute,
        Func<DateTimeOffset>? clock = null,
        Func<TimeSpan, CancellationToken, Task>? delay = null)
    {
        if (limit <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(limit));
        }

        _limit = limit;
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
        _delay = delay ?? ((span, cancellationToken) => Task.Delay(span, cancellationToken));
    }

    public async Task PaceAsync(CancellationToken cancellationToken = default)
    {
        var waits = 0;
        while (true)
        {
            TimeSpan wait;
            lock (_gate)
            {
                var now = _clock();
                while (_hits.Count > 0 && now - _hits.Peek() >= TimeSpan.FromMinutes(1))
                {
                    _hits.Dequeue();
                }

                if (_hits.Count < _limit)
                {
                    _hits.Enqueue(now);
                    return;
                }

                wait = TimeSpan.FromMinutes(1) - (now - _hits.Peek());
                if (wait < TimeSpan.Zero)
                {
                    wait = TimeSpan.Zero;
                }
            }

            waits++;
            if (waits > 2)
            {
                throw new InvalidOperationException("The request pacer clock did not advance.");
            }

            await _delay(wait, cancellationToken).ConfigureAwait(false);
        }
    }
}

public sealed record HistoricalDownloadRequest(string Symbol, DateTimeOffset From, DateTimeOffset To, TradingSession Session);

public sealed record HistoricalDownloadResult(int Requests, int BarsUpserted);

public sealed class HistoricalBarDownloader
{
    private readonly IFubonHistoricalCandles _source;
    private readonly IBarRepository _repository;
    private readonly IRequestPacer _pacer;

    public HistoricalBarDownloader(IFubonHistoricalCandles source, IBarRepository repository, IRequestPacer pacer)
    {
        _source = source;
        _repository = repository;
        _pacer = pacer;
    }

    public async Task<HistoricalDownloadResult> DownloadAsync(
        HistoricalDownloadRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.Symbol);
        var segments = HistoryDownloadPlanner.Plan(request.From, request.To, request.Session);
        var key = new BarSeriesKey(request.Symbol.Trim(), "1 min");
        var inserted = 0;
        foreach (var segment in segments)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await _pacer.PaceAsync(cancellationToken).ConfigureAwait(false);
            var bars = await _source
                .GetHistoricalCandlesAsync(key.Symbol, segment.From, segment.To, segment.Phase, cancellationToken)
                .ConfigureAwait(false);
            var kept = bars.Where(bar => bar.Timestamp >= segment.From && bar.Timestamp <= segment.To).ToArray();
            _repository.Upsert(key, kept);
            inserted += kept.Length;
        }

        return new HistoricalDownloadResult(segments.Count, inserted);
    }
}
