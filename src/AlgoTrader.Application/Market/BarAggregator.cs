using AlgoTrader.Application.Abstractions;
using AlgoTrader.Domain.Market;
using AlgoTrader.Domain.Pricing;
using AlgoTrader.Domain.Sessions;

namespace AlgoTrader.Application.Market;

/// <summary>
/// Local bar synthesis for chart types the broker feed does not provide.
/// Time buckets are labeled by their end timestamp, matching the MultiCharts exports.
/// </summary>
public sealed class BarAggregator : IBarAggregator
{
    public IReadOnlyList<Bar> AggregateTime(IReadOnlyList<Tick> ticks, TimeSpan interval)
    {
        var ordered = Ordered(ticks);
        if (ordered.Count == 0)
        {
            return [];
        }

        var seconds = (long)interval.TotalSeconds;
        if (seconds <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(interval), "Time aggregation interval must be at least one second.");
        }

        var offset = ordered[0].Timestamp.Offset;
        var buckets = new List<BarBuilder>();
        BarBuilder? current = null;
        long? bucket = null;

        foreach (var tick in ordered)
        {
            var start = tick.Timestamp.ToUnixTimeSeconds() / seconds * seconds;
            if (bucket != start)
            {
                current = new BarBuilder(EndLabel(start + seconds, offset));
                buckets.Add(current);
                bucket = start;
            }

            current!.Add(tick.Price, tick.Size);
        }

        return buckets.Select(b => b.Build()).ToArray();
    }

    public IReadOnlyList<Bar> AggregateMinutes(IReadOnlyList<Bar> bars, int minutes, TimeOnly? anchor = null)
    {
        ArgumentNullException.ThrowIfNull(bars);
        if (minutes <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(minutes));
        }

        var origin = anchor ?? new TimeOnly(0, 0);
        var groups = new List<BarBuilder>();
        BarBuilder? current = null;
        long? bucketKey = null;
        foreach (var bar in bars.OrderBy(b => b.Timestamp))
        {
            var minuteOfDay = (bar.ClockTime.Hour * 60) + bar.ClockTime.Minute;
            var originMinute = (origin.Hour * 60) + origin.Minute;
            var delta = minuteOfDay - originMinute;
            if (delta < 0)
            {
                delta += 24 * 60;
            }

            // Source bars are end-labeled, so a stamp exactly on a boundary closes that bucket.
            var bucket = delta == 0 ? 0 : delta % minutes == 0 ? (delta / minutes) - 1 : delta / minutes;
            var key = (bar.CalendarDate.DayNumber * 1000L) + bucket;
            if (bucketKey != key)
            {
                var endMinute = originMinute + ((bucket + 1) * minutes);
                var end = new DateTimeOffset(bar.Timestamp.Date.AddMinutes(endMinute), bar.Timestamp.Offset);
                current = new BarBuilder(end);
                groups.Add(current);
                bucketKey = key;
            }

            current!.Absorb(bar);
        }

        return groups.Select(group => group.Build()).ToArray();
    }

    public IReadOnlyList<Bar> AggregateSessionMinutes(IReadOnlyList<Bar> oneMinuteBars, int minutes, TradingSession session)
    {
        ArgumentNullException.ThrowIfNull(oneMinuteBars);
        ArgumentNullException.ThrowIfNull(session);
        if (minutes <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(minutes));
        }

        var groups = new List<BarBuilder>();
        BarBuilder? current = null;
        string? bucketKey = null;
        foreach (var bar in oneMinuteBars.OrderBy(b => b.Timestamp))
        {
            if (!SessionClock.TryLocateBar(bar.Timestamp, session, out var occurrence))
            {
                continue;
            }

            var elapsed = SessionClock.ElapsedWholeMinutes(occurrence.Open, bar.Timestamp);
            if (elapsed <= 0)
            {
                continue;
            }

            var bucket = (elapsed - 1) / minutes;
            var key = occurrence.Key + ":" + bucket;
            if (bucketKey != key)
            {
                var end = occurrence.Open.AddMinutes((bucket + 1L) * minutes);
                if (end > occurrence.Close)
                {
                    end = occurrence.Close;
                }

                current = new BarBuilder(end);
                groups.Add(current);
                bucketKey = key;
            }

            current!.Absorb(bar);
        }

        return groups.Select(group => group.Build()).ToArray();
    }

    public IReadOnlyList<Bar> AggregateTick(IReadOnlyList<Tick> ticks, int ticksPerBar)
    {
        if (ticksPerBar <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(ticksPerBar));
        }

        var ordered = Ordered(ticks);
        var bars = new List<Bar>();
        BarBuilder? current = null;
        var count = 0;
        foreach (var tick in ordered)
        {
            current ??= new BarBuilder(tick.Timestamp);
            current.Add(tick.Price, tick.Size);
            current.Timestamp = tick.Timestamp;
            count++;
            if (count == ticksPerBar)
            {
                bars.Add(current.Build());
                current = null;
                count = 0;
            }
        }

        if (current is not null)
        {
            bars.Add(current.Build());
        }

        return bars;
    }

    public IReadOnlyList<Bar> AggregateVolume(IReadOnlyList<Tick> ticks, double volumeThreshold)
    {
        PriceMath.RequirePositive(volumeThreshold, nameof(volumeThreshold));
        var ordered = Ordered(ticks);
        var bars = new List<Bar>();
        BarBuilder? current = null;
        foreach (var tick in ordered)
        {
            current ??= new BarBuilder(tick.Timestamp);
            current.Add(tick.Price, tick.Size);
            current.Timestamp = tick.Timestamp;
            if (current.Volume + 1e-9 >= volumeThreshold)
            {
                bars.Add(current.Build());
                current = null;
            }
        }

        if (current is not null)
        {
            bars.Add(current.Build());
        }

        return bars;
    }

    public IReadOnlyList<Bar> AggregateRange(IReadOnlyList<Tick> ticks, double range)
    {
        PriceMath.RequirePositive(range, nameof(range));
        var ordered = Ordered(ticks);
        var bars = new List<Bar>();
        BarBuilder? current = null;
        foreach (var tick in ordered)
        {
            current ??= new BarBuilder(tick.Timestamp);
            current.Add(tick.Price, tick.Size);
            current.Timestamp = tick.Timestamp;
            if (current.High - current.Low + 1e-9 >= range)
            {
                bars.Add(current.Build());
                current = null;
            }
        }

        if (current is not null)
        {
            bars.Add(current.Build());
        }

        return bars;
    }

    public IReadOnlyList<Bar> ToHeikinAshi(IReadOnlyList<Bar> bars)
    {
        ArgumentNullException.ThrowIfNull(bars);
        var result = new List<Bar>(bars.Count);
        double prevOpen = 0;
        double prevClose = 0;
        for (var i = 0; i < bars.Count; i++)
        {
            var bar = bars[i];
            var haClose = (bar.Open + bar.High + bar.Low + bar.Close) / 4d;
            var haOpen = i == 0 ? (bar.Open + bar.Close) / 2d : (prevOpen + prevClose) / 2d;
            var haHigh = Math.Max(bar.High, Math.Max(haOpen, haClose));
            var haLow = Math.Min(bar.Low, Math.Min(haOpen, haClose));
            result.Add(new Bar(bar.Timestamp, haOpen, haHigh, haLow, haClose, bar.Volume));
            prevOpen = haOpen;
            prevClose = haClose;
        }

        return result;
    }

    public IReadOnlyList<Bar> ToRenko(IReadOnlyList<Bar> bars, double brickSize)
    {
        PriceMath.RequirePositive(brickSize, nameof(brickSize));
        if (bars.Count == 0)
        {
            return [];
        }

        var bricks = new List<Bar>();
        var last = Math.Floor(bars[0].Close / brickSize) * brickSize;
        foreach (var bar in bars)
        {
            while (bar.Close >= last + brickSize)
            {
                var open = last;
                last += brickSize;
                bricks.Add(new Bar(bar.Timestamp, open, last, open, last, 0));
            }

            while (bar.Close <= last - brickSize)
            {
                var open = last;
                last -= brickSize;
                bricks.Add(new Bar(bar.Timestamp, open, open, last, last, 0));
            }
        }

        return bricks;
    }

    public IReadOnlyList<Bar> ToKagi(IReadOnlyList<Bar> bars, double reversal)
    {
        PriceMath.RequirePositive(reversal, nameof(reversal));
        if (bars.Count == 0)
        {
            return [];
        }

        var result = new List<Bar>();
        var anchor = bars[0].Close;
        var extreme = anchor;
        var direction = 0;
        foreach (var bar in bars.Skip(1))
        {
            var price = bar.Close;
            if (direction >= 0 && price >= extreme)
            {
                extreme = price;
                direction = 1;
            }
            else if (direction <= 0 && price <= extreme)
            {
                extreme = price;
                direction = direction == 0 ? -1 : direction;
            }

            if (direction > 0 && extreme - price >= reversal)
            {
                result.Add(Leg(bar.Timestamp, anchor, extreme));
                anchor = extreme;
                extreme = price;
                direction = -1;
            }
            else if (direction < 0 && price - extreme >= reversal)
            {
                result.Add(Leg(bar.Timestamp, anchor, extreme));
                anchor = extreme;
                extreme = price;
                direction = 1;
            }
        }

        if (Math.Abs(extreme - anchor) > 1e-9)
        {
            result.Add(Leg(bars[^1].Timestamp, anchor, extreme));
        }

        return result;
    }

    public IReadOnlyList<Bar> ToLineBreak(IReadOnlyList<Bar> bars, int lines)
    {
        if (lines < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(lines));
        }

        if (bars.Count == 0)
        {
            return [];
        }

        var result = new List<Bar>();
        double? reference = null;
        foreach (var bar in bars)
        {
            if (reference is null)
            {
                reference = bar.Close;
                continue;
            }

            if (result.Count == 0)
            {
                if (Math.Abs(bar.Close - reference.Value) < 1e-9)
                {
                    continue;
                }

                result.Add(Leg(bar.Timestamp, reference.Value, bar.Close));
                continue;
            }

            var up = bar.Close > result[^1].High;
            var down = bar.Close < result[^1].Low;
            if (!up && !down)
            {
                continue;
            }

            var recent = result.TakeLast(lines).ToArray();
            var continuingUp = result[^1].Close >= result[^1].Open && up;
            var continuingDown = result[^1].Close < result[^1].Open && down;
            var reverseUp = result[^1].Close < result[^1].Open && bar.Close > recent.Max(l => l.High);
            var reverseDown = result[^1].Close >= result[^1].Open && bar.Close < recent.Min(l => l.Low);
            if (continuingUp || continuingDown || reverseUp || reverseDown)
            {
                var open = continuingUp || reverseUp ? result[^1].High : result[^1].Low;
                if (reverseUp)
                {
                    open = result[^1].Low;
                }
                else if (reverseDown)
                {
                    open = result[^1].High;
                }

                result.Add(Leg(bar.Timestamp, open, bar.Close));
            }
        }

        return result;
    }

    public IReadOnlyList<Bar> ToPointAndFigure(IReadOnlyList<Bar> bars, double boxSize, int reversalBoxes)
    {
        PriceMath.RequirePositive(boxSize, nameof(boxSize));
        if (reversalBoxes < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(reversalBoxes));
        }

        if (bars.Count == 0)
        {
            return [];
        }

        var result = new List<Bar>();
        var direction = 1;
        var columnLow = Math.Floor(bars[0].Close / boxSize) * boxSize;
        var columnHigh = columnLow;
        foreach (var bar in bars)
        {
            var price = bar.Close;
            if (direction > 0)
            {
                while (price >= columnHigh + boxSize)
                {
                    columnHigh += boxSize;
                }

                if (price <= columnHigh - (reversalBoxes * boxSize))
                {
                    result.Add(new Bar(bar.Timestamp, columnLow, columnHigh, columnLow, columnHigh, 0));
                    direction = -1;
                    columnHigh -= boxSize;
                    columnLow = columnHigh;
                    while (price <= columnLow - boxSize)
                    {
                        columnLow -= boxSize;
                    }
                }
            }
            else
            {
                while (price <= columnLow - boxSize)
                {
                    columnLow -= boxSize;
                }

                if (price >= columnLow + (reversalBoxes * boxSize))
                {
                    result.Add(new Bar(bar.Timestamp, columnHigh, columnHigh, columnLow, columnLow, 0));
                    direction = 1;
                    columnLow += boxSize;
                    columnHigh = columnLow;
                    while (price >= columnHigh + boxSize)
                    {
                        columnHigh += boxSize;
                    }
                }
            }
        }

        if (direction > 0)
        {
            result.Add(new Bar(bars[^1].Timestamp, columnLow, columnHigh, columnLow, columnHigh, 0));
        }
        else
        {
            result.Add(new Bar(bars[^1].Timestamp, columnHigh, columnHigh, columnLow, columnLow, 0));
        }

        return result;
    }

    private static List<Tick> Ordered(IReadOnlyList<Tick> ticks)
    {
        ArgumentNullException.ThrowIfNull(ticks);
        return ticks.OrderBy(t => t.Timestamp).ToList();
    }

    private static DateTimeOffset EndLabel(long unixSeconds, TimeSpan offset) =>
        DateTimeOffset.FromUnixTimeSeconds(unixSeconds).ToOffset(offset);

    private static Bar Leg(DateTimeOffset time, double from, double to)
    {
        var high = Math.Max(from, to);
        var low = Math.Min(from, to);
        return new Bar(time, from, high, low, to, 0);
    }

    private sealed class BarBuilder
    {
        public BarBuilder(DateTimeOffset timestamp)
        {
            Timestamp = timestamp;
        }

        public DateTimeOffset Timestamp { get; set; }

        public double Open { get; private set; }

        public double High { get; private set; }

        public double Low { get; private set; }

        public double Close { get; private set; }

        public double Volume { get; private set; }

        private bool _started;

        public void Absorb(Bar bar)
        {
            if (!_started)
            {
                Open = bar.Open;
                High = bar.High;
                Low = bar.Low;
                Close = bar.Close;
                _started = true;
            }
            else
            {
                High = Math.Max(High, bar.High);
                Low = Math.Min(Low, bar.Low);
                Close = bar.Close;
            }

            Volume += bar.Volume;
        }

        public void Add(double price, double size)
        {
            if (!_started)
            {
                Open = High = Low = Close = price;
                _started = true;
            }
            else
            {
                High = Math.Max(High, price);
                Low = Math.Min(Low, price);
                Close = price;
            }

            Volume += size;
        }

        public Bar Build() => new(Timestamp, Open, High, Low, Close, Volume);
    }
}
