using AlgoTrader.Application.Abstractions;
using AlgoTrader.Application.Market;
using AlgoTrader.Domain.Market;
using AlgoTrader.Domain.Sessions;

namespace AlgoTrader.Application.Charts;

public sealed record ChartSeriesRequest(
    string Symbol,
    ChartTransformType Transform,
    int Interval,
    DateTimeOffset? From = null,
    DateTimeOffset? To = null,
    int Reversal = 3,
    TradingSession? Session = null);

public sealed record ChartSeriesResult(IReadOnlyList<Bar> Bars, bool ApproximatedFromMinuteBars);

/// <summary>
/// Turns the stored 1-minute series (and the tick archive, when it has prints) into a chart series.
/// Time bars are session-aligned. Tick, volume, and range bars fall back to one print per
/// 1-minute close when the tick archive is empty, and say so.
/// </summary>
public sealed class ChartSeriesBuilder
{
    private readonly IBarRepository _bars;
    private readonly ITickRecorder _ticks;
    private readonly IBarAggregator _aggregator;

    public ChartSeriesBuilder(IBarRepository bars, ITickRecorder ticks, IBarAggregator aggregator)
    {
        _bars = bars;
        _ticks = ticks;
        _aggregator = aggregator;
    }

    public ChartSeriesResult Build(ChartSeriesRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (string.IsNullOrWhiteSpace(request.Symbol))
        {
            throw new ArgumentException("Symbol is required.", nameof(request));
        }

        if (request.Interval <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(request), "Interval must be positive.");
        }

        if (request.Reversal < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(request), "Reversal must be at least 1.");
        }

        var symbol = request.Symbol.Trim();
        var session = request.Session ?? TradingSession.TaiwanIndexFutures;
        return request.Transform switch
        {
            ChartTransformType.Time => new ChartSeriesResult(SessionMinutes(symbol, request, session), false),
            ChartTransformType.HeikinAshi => new ChartSeriesResult(
                _aggregator.ToHeikinAshi(SessionMinutes(symbol, request, session)),
                false),
            ChartTransformType.Renko => new ChartSeriesResult(_aggregator.ToRenko(OneMinute(symbol, request), request.Interval), false),
            ChartTransformType.Kagi => new ChartSeriesResult(_aggregator.ToKagi(OneMinute(symbol, request), request.Interval), false),
            ChartTransformType.LineBreak => new ChartSeriesResult(_aggregator.ToLineBreak(OneMinute(symbol, request), request.Interval), false),
            ChartTransformType.PointAndFigure => new ChartSeriesResult(
                _aggregator.ToPointAndFigure(OneMinute(symbol, request), request.Interval, request.Reversal),
                false),
            ChartTransformType.Tick => FromPrints(symbol, request, ticks => _aggregator.AggregateTick(ticks, request.Interval)),
            ChartTransformType.Volume => FromPrints(symbol, request, ticks => _aggregator.AggregateVolume(ticks, request.Interval)),
            ChartTransformType.Range => FromPrints(symbol, request, ticks => _aggregator.AggregateRange(ticks, request.Interval)),
            _ => throw new ArgumentOutOfRangeException(nameof(request), request.Transform, "Unknown chart transform."),
        };
    }

    private ChartSeriesResult FromPrints(string symbol, ChartSeriesRequest request, Func<IReadOnlyList<Tick>, IReadOnlyList<Bar>> build)
    {
        var (ticks, approximated) = LoadPrints(symbol, request);
        return new ChartSeriesResult(build(ticks), approximated);
    }

    private (IReadOnlyList<Tick> Ticks, bool Approximated) LoadPrints(string symbol, ChartSeriesRequest request)
    {
        var from = request.From ?? DateTimeOffset.MinValue;
        var to = request.To ?? DateTimeOffset.MaxValue;
        var recorded = _ticks.Query(symbol, from, to);
        if (recorded.Count > 0)
        {
            return (recorded, false);
        }

        var synthetic = OneMinute(symbol, request)
            .Select(bar => new Tick(bar.Timestamp, symbol, bar.Close, bar.Volume))
            .ToArray();
        return (synthetic, true);
    }

    private IReadOnlyList<Bar> SessionMinutes(string symbol, ChartSeriesRequest request, TradingSession session)
    {
        return _aggregator.AggregateSessionMinutes(OneMinute(symbol, request), request.Interval, session);
    }

    private IReadOnlyList<Bar> OneMinute(string symbol, ChartSeriesRequest request)
    {
        return _bars.Get(new BarSeriesKey(symbol, "1 min"), request.From, request.To);
    }
}
