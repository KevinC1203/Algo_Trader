using AlgoTrader.Domain.Market;

namespace AlgoTrader.Application.Backtesting;

/// <summary>
/// OHLC path used when IOG is on and no tick archive exists.
/// An up bar walks open, low, high, close. A down bar walks open, high, low, close.
/// </summary>
public static class BarMagnifier
{
    public static IReadOnlyList<double> Path(Bar bar)
    {
        ArgumentNullException.ThrowIfNull(bar);
        var up = bar.Close >= bar.Open;
        var raw = up
            ? new[] { bar.Open, bar.Low, bar.High, bar.Close }
            : new[] { bar.Open, bar.High, bar.Low, bar.Close };
        var path = new List<double>(4);
        foreach (var price in raw)
        {
            if (path.Count == 0 || Math.Abs(path[^1] - price) > 1e-9)
            {
                path.Add(price);
            }
        }

        return path;
    }
}

/// <summary>Struct-of-arrays view of a bar series. One instance is private to the engine that built it.</summary>
public sealed class BarColumns
{
    private readonly long[] _time;
    private readonly double[] _open;
    private readonly double[] _high;
    private readonly double[] _low;
    private readonly double[] _close;
    private readonly double[] _volume;

    public BarColumns(IReadOnlyList<Bar> bars)
    {
        ArgumentNullException.ThrowIfNull(bars);
        Count = bars.Count;
        _time = new long[Count];
        _open = new double[Count];
        _high = new double[Count];
        _low = new double[Count];
        _close = new double[Count];
        _volume = new double[Count];
        for (var i = 0; i < Count; i++)
        {
            _time[i] = bars[i].Timestamp.ToUnixTimeMilliseconds();
            _open[i] = bars[i].Open;
            _high[i] = bars[i].High;
            _low[i] = bars[i].Low;
            _close[i] = bars[i].Close;
            _volume[i] = bars[i].Volume;
        }
    }

    public int Count { get; }

    public long TimeUnixMilliseconds(int index) => _time[index];

    public double Open(int index) => _open[index];

    public double High(int index) => _high[index];

    public double Low(int index) => _low[index];

    public double Close(int index) => _close[index];

    public double Volume(int index) => _volume[index];

    public ReadOnlySpan<double> Closes => _close;
}

/// <summary>Indicator series cached by parameter. The cache is not shared across engines.</summary>
public sealed class IndicatorCache
{
    private readonly Dictionary<string, double[]> _series = new(StringComparer.Ordinal);

    public int Misses { get; private set; }

    public double[] Sma(BarColumns bars, int period)
    {
        if (period < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(period));
        }

        var key = "sma:" + period.ToString(System.Globalization.CultureInfo.InvariantCulture);
        if (_series.TryGetValue(key, out var cached))
        {
            return cached;
        }

        Misses++;
        var values = new double[bars.Count];
        double sum = 0;
        for (var i = 0; i < bars.Count; i++)
        {
            sum += bars.Close(i);
            if (i >= period)
            {
                sum -= bars.Close(i - period);
            }

            var length = Math.Min(i + 1, period);
            values[i] = sum / length;
        }

        _series[key] = values;
        return values;
    }
}

public enum BacktestPrecision
{
    BarClose,
    MagnifiedOneMinute,
    Tick,
}
