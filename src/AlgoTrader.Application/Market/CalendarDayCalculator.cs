using AlgoTrader.Domain.Market;

namespace AlgoTrader.Application.Market;

/// <summary>
/// Calendar-day HighD / LowD / CloseD.
/// Days are the calendar date of the bar timestamp (the date in the MultiCharts export),
/// not the TAIFEX trading date. A night-session bar after midnight therefore belongs to
/// the new calendar day. <c>daysBack</c> 0 is the current day up to and including the
/// bar being calculated. Positive offsets are completed prior calendar days.
/// </summary>
public sealed class CalendarDayCalculator
{
    private readonly IReadOnlyList<Bar> _bars;
    private readonly int[] _ordinal;
    private readonly double[] _runningHigh;
    private readonly double[] _runningLow;
    private readonly List<double> _priorHigh = [];
    private readonly List<double> _priorLow = [];
    private readonly List<double> _priorClose = [];

    public CalendarDayCalculator(IReadOnlyList<Bar> bars)
    {
        ArgumentNullException.ThrowIfNull(bars);
        _bars = bars;
        _ordinal = new int[bars.Count];
        _runningHigh = new double[bars.Count];
        _runningLow = new double[bars.Count];

        DateOnly? current = null;
        var ordinal = -1;
        double dayHigh = 0;
        double dayLow = 0;
        double dayClose = 0;

        for (var i = 0; i < bars.Count; i++)
        {
            var bar = bars[i];
            var date = bar.CalendarDate;
            if (current != date)
            {
                if (current is not null)
                {
                    _priorHigh.Add(dayHigh);
                    _priorLow.Add(dayLow);
                    _priorClose.Add(dayClose);
                }

                current = date;
                ordinal++;
                dayHigh = bar.High;
                dayLow = bar.Low;
            }
            else
            {
                dayHigh = Math.Max(dayHigh, bar.High);
                dayLow = Math.Min(dayLow, bar.Low);
            }

            dayClose = bar.Close;
            _ordinal[i] = ordinal;
            _runningHigh[i] = dayHigh;
            _runningLow[i] = dayLow;
        }
    }

    public double HighD(int barIndex, int daysBack) => daysBack == 0
        ? _runningHigh[Check(barIndex, daysBack)]
        : _priorHigh[PriorIndex(barIndex, daysBack)];

    public double LowD(int barIndex, int daysBack) => daysBack == 0
        ? _runningLow[Check(barIndex, daysBack)]
        : _priorLow[PriorIndex(barIndex, daysBack)];

    public double CloseD(int barIndex, int daysBack) => daysBack == 0
        ? _bars[Check(barIndex, daysBack)].Close
        : _priorClose[PriorIndex(barIndex, daysBack)];

    private int Check(int barIndex, int daysBack)
    {
        if (daysBack < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(daysBack));
        }

        if ((uint)barIndex >= (uint)_bars.Count)
        {
            throw new ArgumentOutOfRangeException(nameof(barIndex));
        }

        return barIndex;
    }

    private int PriorIndex(int barIndex, int daysBack)
    {
        Check(barIndex, daysBack);
        var target = _ordinal[barIndex] - daysBack;
        if (target < 0 || target >= _priorHigh.Count)
        {
            throw new InvalidOperationException(
                $"Daily history daysBack={daysBack} is not available at bar {barIndex} (calendar ordinal {_ordinal[barIndex]}).");
        }

        return target;
    }
}
