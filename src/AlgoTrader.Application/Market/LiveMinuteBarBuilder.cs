using AlgoTrader.Domain.Market;
using AlgoTrader.Domain.Sessions;

namespace AlgoTrader.Application.Market;

/// <summary>
/// Builds end-labeled one-minute bars from a tick stream. Buckets follow
/// <see cref="TradingSession"/> day/night grids.
/// </summary>
public sealed class LiveMinuteBarBuilder
{
    private readonly TradingSession _session;
    private readonly List<Bar> _completed = [];
    private DateTimeOffset? _bucketEnd;
    private double _open;
    private double _high;
    private double _low;
    private double _close;
    private double _volume;

    public LiveMinuteBarBuilder(TradingSession session)
    {
        _session = session;
    }

    public IReadOnlyList<Bar> Completed => _completed;

    public Bar? TryCloseBucket(DateTimeOffset tickTime, double price, double size, out bool closed)
    {
        closed = false;
        if (_bucketEnd is null)
        {
            StartBucket(tickTime, price, size);
            return null;
        }

        if (tickTime <= _bucketEnd.Value)
        {
            UpdateBucket(price, size);
            return null;
        }

        var bar = FinishBucket();
        closed = true;
        StartBucket(tickTime, price, size);
        return bar;
    }

    public Bar? ForceClose()
    {
        if (_bucketEnd is null)
        {
            return null;
        }

        return FinishBucket();
    }

    private void StartBucket(DateTimeOffset tickTime, double price, double size)
    {
        _bucketEnd = AlignEndLabel(tickTime);
        _open = price;
        _high = price;
        _low = price;
        _close = price;
        _volume = size;
    }

    private void UpdateBucket(double price, double size)
    {
        _high = Math.Max(_high, price);
        _low = Math.Min(_low, price);
        _close = price;
        _volume += size;
    }

    private Bar FinishBucket()
    {
        var bar = new Bar(_bucketEnd!.Value, _open, _high, _low, _close, _volume);
        _completed.Add(bar);
        _bucketEnd = null;
        return bar;
    }

    private DateTimeOffset AlignEndLabel(DateTimeOffset tickTime)
    {
        var local = tickTime.ToOffset(TimeSpan.FromHours(8));
        var time = TimeOnly.FromTimeSpan(local.TimeOfDay);
        if (_session.IsIn(SessionPhase.Day, time) || _session.IsIn(SessionPhase.Night, time))
        {
            var minute = new DateTimeOffset(local.Year, local.Month, local.Day, local.Hour, local.Minute, 0, local.Offset)
                .AddMinutes(1);
            return minute;
        }

        return tickTime;
    }
}