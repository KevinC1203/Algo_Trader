using AlgoTrader.Domain.Pricing;

namespace AlgoTrader.Domain.Market;

/// <summary>
/// One OHLCV bar. <see cref="Timestamp"/> is the bar's time label.
/// MultiCharts ASCII exports used by Kevin label bars by their end time
/// (a 08:45–08:50 TX bar is stamped 08:50). Volume is double because later
/// TX exports exceed Int32 and can represent turnover as well as contracts.
/// </summary>
public sealed record Bar
{
    public Bar(DateTimeOffset timestamp, double open, double high, double low, double close, double volume)
    {
        PriceMath.RequireFinite(open, nameof(open));
        PriceMath.RequireFinite(high, nameof(high));
        PriceMath.RequireFinite(low, nameof(low));
        PriceMath.RequireFinite(close, nameof(close));
        PriceMath.RequireFinite(volume, nameof(volume));

        if (volume < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(volume), volume, "Volume cannot be negative.");
        }

        const double tolerance = 1e-8;
        if (high + tolerance < open || high + tolerance < close || high + tolerance < low)
        {
            throw new ArgumentException($"High {high} is below open/close/low at {timestamp:O}.");
        }

        if (low - tolerance > open || low - tolerance > close)
        {
            throw new ArgumentException($"Low {low} is above open/close at {timestamp:O}.");
        }

        Timestamp = timestamp;
        Open = open;
        High = high;
        Low = low;
        Close = close;
        Volume = volume;
    }

    public DateTimeOffset Timestamp { get; init; }
    public double Open { get; init; }
    public double High { get; init; }
    public double Low { get; init; }
    public double Close { get; init; }
    public double Volume { get; init; }

    public DateOnly CalendarDate => DateOnly.FromDateTime(Timestamp.DateTime);

    public TimeOnly ClockTime => TimeOnly.FromTimeSpan(Timestamp.TimeOfDay);
}
