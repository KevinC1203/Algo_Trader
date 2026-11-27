using AlgoTrader.Domain.Sessions;

namespace AlgoTrader.Application.Market;

/// <summary>
/// TAIFEX-style session grid. One-minute bars are end-labeled, so a bar belongs to a
/// session when its timestamp is inside (open, close]. Night sessions that cross
/// midnight keep a single open anchor (15:00) so N-minute buckets do not restart at 00:00.
/// </summary>
public static class SessionClock
{
    public readonly record struct SessionOccurrence(string Key, SessionPhase Phase, DateTimeOffset Open, DateTimeOffset Close);

    public readonly record struct SessionSlice(DateTimeOffset From, DateTimeOffset To, SessionPhase Phase);

    public static bool TryLocateBar(DateTimeOffset timestamp, TradingSession session, out SessionOccurrence occurrence)
    {
        ArgumentNullException.ThrowIfNull(session);
        var offset = timestamp.Offset;
        var date = DateOnly.FromDateTime(timestamp.DateTime);
        var time = TimeOnly.FromTimeSpan(timestamp.TimeOfDay);

        if (time > session.Day.Start && time <= session.Day.End)
        {
            var (open, close) = Bounds(date, session.Day, offset);
            occurrence = new SessionOccurrence($"D:{date:yyyy-MM-dd}", SessionPhase.Day, open, close);
            return true;
        }

        if (session.Night is { } night && TryNight(date, time, night, offset, out occurrence))
        {
            return true;
        }

        occurrence = default;
        return false;
    }

    /// <summary>Closed session windows that intersect <paramref name="from"/>..<paramref name="to"/>.</summary>
    public static IReadOnlyList<SessionSlice> SliceRange(DateTimeOffset from, DateTimeOffset to, TradingSession session)
    {
        ArgumentNullException.ThrowIfNull(session);
        if (to < from)
        {
            throw new ArgumentOutOfRangeException(nameof(to), "Range end is before the start.");
        }

        var offset = from.Offset;
        var end = to.ToOffset(offset);
        var first = DateOnly.FromDateTime(from.DateTime).AddDays(-1);
        var last = DateOnly.FromDateTime(end.DateTime);
        var slices = new List<SessionSlice>();
        for (var date = first; date <= last; date = date.AddDays(1))
        {
            Add(slices, from, end, Bounds(date, session.Day, offset), SessionPhase.Day);
            if (session.Night is { } night)
            {
                Add(slices, from, end, Bounds(date, night, offset), SessionPhase.Night);
            }
        }

        return slices;
    }

    /// <summary>
    /// Whole minutes from <paramref name="open"/> to an end label.
    /// Exact minute boundaries stay exact. A sub-minute stamp rounds to the nearest minute
    /// so a print just after the open still lands in the first one-minute bucket.
    /// </summary>
    public static int ElapsedWholeMinutes(DateTimeOffset open, DateTimeOffset stamp)
    {
        var ticks = (stamp - open).Ticks;
        if (ticks <= 0)
        {
            return 0;
        }

        var minute = TimeSpan.TicksPerMinute;
        var whole = ticks / minute;
        var remainder = ticks % minute;
        if (remainder * 2 >= minute)
        {
            whole++;
        }

        return (int)whole;
    }

    /// <summary>End label of the one-minute bar that owns this print. An exact minute is that bar's close.</summary>
    public static DateTimeOffset MinuteBarEnd(DateTimeOffset time)
    {
        var truncated = new DateTimeOffset(time.Year, time.Month, time.Day, time.Hour, time.Minute, 0, time.Offset);
        return time == truncated ? truncated : truncated.AddMinutes(1);
    }

    private static bool TryNight(DateOnly date, TimeOnly time, SessionWindow night, TimeSpan offset, out SessionOccurrence occurrence)
    {
        if (!night.CrossesMidnight)
        {
            if (time > night.Start && time <= night.End)
            {
                var (open, close) = Bounds(date, night, offset);
                occurrence = new SessionOccurrence($"N:{date:yyyy-MM-dd}", SessionPhase.Night, open, close);
                return true;
            }

            occurrence = default;
            return false;
        }

        if (time > night.Start)
        {
            var (open, close) = Bounds(date, night, offset);
            occurrence = new SessionOccurrence($"N:{date:yyyy-MM-dd}", SessionPhase.Night, open, close);
            return true;
        }

        if (time <= night.End)
        {
            var openDate = date.AddDays(-1);
            var (open, close) = Bounds(openDate, night, offset);
            occurrence = new SessionOccurrence($"N:{openDate:yyyy-MM-dd}", SessionPhase.Night, open, close);
            return true;
        }

        occurrence = default;
        return false;
    }

    private static (DateTimeOffset Open, DateTimeOffset Close) Bounds(DateOnly date, SessionWindow window, TimeSpan offset)
    {
        var open = new DateTimeOffset(date.ToDateTime(window.Start), offset);
        var closeDate = window.CrossesMidnight ? date.AddDays(1) : date;
        var close = new DateTimeOffset(closeDate.ToDateTime(window.End), offset);
        return (open, close);
    }

    private static void Add(
        List<SessionSlice> slices,
        DateTimeOffset from,
        DateTimeOffset to,
        (DateTimeOffset Open, DateTimeOffset Close) window,
        SessionPhase phase)
    {
        var start = window.Open > from ? window.Open : from;
        var end = window.Close < to ? window.Close : to;
        if (start <= end)
        {
            slices.Add(new SessionSlice(start, end, phase));
        }
    }
}
