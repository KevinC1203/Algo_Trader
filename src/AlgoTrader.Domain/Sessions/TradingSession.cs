namespace AlgoTrader.Domain.Sessions;

public enum SessionPhase
{
    Day,
    Night,
    Any,
}

/// <summary>
/// Inclusive clock window. Night sessions may cross midnight (TX night is 15:00–05:00).
/// </summary>
public sealed record SessionWindow(TimeOnly Start, TimeOnly End, bool CrossesMidnight = false)
{
    public bool Contains(TimeOnly time)
    {
        if (!CrossesMidnight)
        {
            return time >= Start && time <= End;
        }

        return time >= Start || time <= End;
    }
}

/// <summary>
/// Day plus optional night session. The default matches TAIFEX index futures:
/// day 08:45–13:45 and night 15:00–05:00, taken from Kevin's bar files and the
/// TX_EKel14 fills that print in the night session (20:18, 23:48, 02:48).
/// </summary>
public sealed record TradingSession(SessionWindow Day, SessionWindow? Night)
{
    public static TradingSession TaiwanIndexFutures { get; } = new(
        new SessionWindow(new TimeOnly(8, 45), new TimeOnly(13, 45)),
        new SessionWindow(new TimeOnly(15, 0), new TimeOnly(5, 0), CrossesMidnight: true));

    public bool IsDay(TimeOnly time) => Day.Contains(time);

    public bool IsNight(TimeOnly time) => Night?.Contains(time) == true;

    public bool Contains(TimeOnly time) => IsDay(time) || IsNight(time);

    public bool IsIn(SessionPhase phase, TimeOnly time) => phase switch
    {
        SessionPhase.Day => IsDay(time),
        SessionPhase.Night => IsNight(time),
        SessionPhase.Any => Contains(time),
        _ => false,
    };
}
