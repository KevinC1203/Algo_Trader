using AlgoTrader.Application.Abstractions;
using AlgoTrader.Domain.Market;
using AlgoTrader.Domain.Sessions;

namespace AlgoTrader.Application.Market;

public sealed record GapFillRequest(string Symbol, DateOnly TradingDate, DateTimeOffset Now);

public sealed record GapFillResult(int CandlesUpserted, int NewPrints, int TailBars, bool HistoricalReconcile);

/// <summary>
/// Reconnect recovery for the Fubon feed: intraday 1-minute candles, then paged intraday
/// trades for the open tail (deduped by serial), then a historical candle replace at or after 17:30.
/// </summary>
public sealed class ReconnectGapFiller
{
    private readonly IBarRepository _bars;
    private readonly ITickRecorder _ticks;
    private readonly IFubonIntradaySource _source;
    private readonly TradingSession _session;

    public ReconnectGapFiller(IBarRepository bars, ITickRecorder ticks, IFubonIntradaySource source)
        : this(bars, ticks, source, TradingSession.TaiwanIndexFutures)
    {
    }

    public ReconnectGapFiller(IBarRepository bars, ITickRecorder ticks, IFubonIntradaySource source, TradingSession session)
    {
        _bars = bars;
        _ticks = ticks;
        _source = source;
        _session = session;
    }

    public async Task<GapFillResult> FillAsync(GapFillRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.Symbol);
        var symbol = request.Symbol.Trim();
        var key = new BarSeriesKey(symbol, "1 min");

        var candles = await _source.GetIntradayCandlesAsync(symbol, request.TradingDate, cancellationToken).ConfigureAwait(false);
        _bars.Upsert(key, candles);
        var lastCandle = candles.OrderBy(bar => bar.Timestamp).LastOrDefault();

        var prints = new List<IntradayTrade>();
        var recorded = 0;
        string? cursor = null;
        var pages = 0;
        do
        {
            var page = await _source.GetIntradayTradesAsync(symbol, request.TradingDate, cursor, cancellationToken).ConfigureAwait(false);
            foreach (var trade in page.Trades)
            {
                if (trade.Serial < 0 || _ticks.HasSerial(symbol, trade.Serial))
                {
                    continue;
                }

                _ticks.Record(new Tick(trade.Timestamp, symbol, trade.Price, trade.Size, serial: trade.Serial));
                recorded++;
                if (lastCandle is null || trade.Timestamp > lastCandle.Timestamp)
                {
                    prints.Add(trade);
                }
            }

            cursor = string.IsNullOrEmpty(page.NextCursor) ? null : page.NextCursor;
            pages++;
            if (pages > 10_000)
            {
                throw new InvalidOperationException("Intraday trade paging did not end.");
            }
        }
        while (cursor is not null);

        var tail = BuildTail(prints);
        _bars.Upsert(key, tail);

        var reconciled = false;
        if (ShouldReconcile(request.TradingDate, request.Now))
        {
            var historical = await _source.GetHistoricalCandlesAsync(symbol, request.TradingDate, cancellationToken).ConfigureAwait(false);
            Reconcile(key, request.TradingDate, historical);
            reconciled = true;
        }

        return new GapFillResult(candles.Count, recorded, tail.Count, reconciled);
    }

    public static bool ShouldReconcile(DateOnly tradingDate, DateTimeOffset now)
    {
        var today = DateOnly.FromDateTime(now.DateTime);
        if (today > tradingDate)
        {
            return true;
        }

        if (today < tradingDate)
        {
            return false;
        }

        return now.TimeOfDay >= new TimeSpan(17, 30, 0);
    }

    private void Reconcile(BarSeriesKey key, DateOnly tradingDate, IReadOnlyList<Bar> historical)
    {
        var official = historical.Select(bar => bar.Timestamp).ToHashSet();
        var kept = _bars.Get(key).Where(bar =>
        {
            if (official.Contains(bar.Timestamp))
            {
                return false;
            }

            return !IsDayBar(bar, tradingDate);
        }).ToList();
        kept.AddRange(historical);
        _bars.Replace(key, kept);
    }

    private bool IsDayBar(Bar bar, DateOnly tradingDate)
    {
        return SessionClock.TryLocateBar(bar.Timestamp, _session, out var occurrence)
            && occurrence.Phase == SessionPhase.Day
            && DateOnly.FromDateTime(occurrence.Open.DateTime) == tradingDate;
    }

    private static IReadOnlyList<Bar> BuildTail(IReadOnlyList<IntradayTrade> prints)
    {
        var groups = new List<BarBuilder>();
        BarBuilder? current = null;
        DateTimeOffset? end = null;
        foreach (var trade in prints.OrderBy(item => item.Timestamp).ThenBy(item => item.Serial))
        {
            var bucket = SessionClock.MinuteBarEnd(trade.Timestamp);
            if (end != bucket)
            {
                current = new BarBuilder(bucket);
                groups.Add(current);
                end = bucket;
            }

            current!.Add(trade.Price, trade.Size);
        }

        return groups.Select(group => group.Build()).ToArray();
    }

    private sealed class BarBuilder
    {
        private bool _started;

        public BarBuilder(DateTimeOffset timestamp)
        {
            Timestamp = timestamp;
        }

        public DateTimeOffset Timestamp { get; }

        public double Open { get; private set; }

        public double High { get; private set; }

        public double Low { get; private set; }

        public double Close { get; private set; }

        public double Volume { get; private set; }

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
