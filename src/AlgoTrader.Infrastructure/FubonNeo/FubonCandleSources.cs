using AlgoTrader.Application.Abstractions;
using AlgoTrader.Application.Market;
using AlgoTrader.Domain.Market;
using AlgoTrader.Domain.Sessions;

namespace AlgoTrader.Infrastructure.FubonNeo;

/// <summary>
/// Offline stand-in. Historical and intraday reads come from the local 1-minute series.
/// Trade pages are empty until a live socket is attached.
/// </summary>
public sealed class RepositoryFubonCandleSource : IFubonHistoricalCandles, IFubonIntradaySource
{
    private readonly IBarRepository _bars;
    private readonly TradingSession _session;

    public RepositoryFubonCandleSource(IBarRepository bars)
        : this(bars, TradingSession.TaiwanIndexFutures)
    {
    }

    public RepositoryFubonCandleSource(IBarRepository bars, TradingSession session)
    {
        _bars = bars;
        _session = session;
    }

    public Task<IReadOnlyList<Bar>> GetHistoricalCandlesAsync(
        string symbol,
        DateTimeOffset from,
        DateTimeOffset to,
        SessionPhase phase,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var bars = _bars.Get(new BarSeriesKey(symbol, "1 min"), from, to);
        if (phase == SessionPhase.Any)
        {
            return Task.FromResult(bars);
        }

        IReadOnlyList<Bar> filtered = bars
            .Where(bar => SessionClock.TryLocateBar(bar.Timestamp, _session, out var occurrence) && occurrence.Phase == phase)
            .ToArray();
        return Task.FromResult(filtered);
    }

    public Task<IReadOnlyList<Bar>> GetIntradayCandlesAsync(string symbol, DateOnly tradingDate, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(OnDate(symbol, tradingDate));
    }

    public Task<IntradayTradePage> GetIntradayTradesAsync(
        string symbol,
        DateOnly tradingDate,
        string? cursor,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        _ = symbol;
        _ = tradingDate;
        _ = cursor;
        return Task.FromResult(new IntradayTradePage([], null));
    }

    public Task<IReadOnlyList<Bar>> GetHistoricalCandlesAsync(string symbol, DateOnly tradingDate, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(OnDate(symbol, tradingDate));
    }

    private IReadOnlyList<Bar> OnDate(string symbol, DateOnly tradingDate)
    {
        return _bars.Get(new BarSeriesKey(symbol, "1 min"))
            .Where(bar => bar.CalendarDate == tradingDate)
            .ToArray();
    }
}

/// <summary>
/// Placeholder for the live adapter. SDK types such as Fubon.SDK belong in this file only.
/// </summary>
public sealed class FubonSdkCandleSource : IFubonHistoricalCandles, IFubonIntradaySource
{
    public Task<IReadOnlyList<Bar>> GetHistoricalCandlesAsync(
        string symbol,
        DateTimeOffset from,
        DateTimeOffset to,
        SessionPhase phase,
        CancellationToken cancellationToken = default)
    {
        throw new FubonAdapterUnavailableException();
    }

    public Task<IReadOnlyList<Bar>> GetIntradayCandlesAsync(string symbol, DateOnly tradingDate, CancellationToken cancellationToken = default)
    {
        throw new FubonAdapterUnavailableException();
    }

    public Task<IntradayTradePage> GetIntradayTradesAsync(
        string symbol,
        DateOnly tradingDate,
        string? cursor,
        CancellationToken cancellationToken = default)
    {
        throw new FubonAdapterUnavailableException();
    }

    public Task<IReadOnlyList<Bar>> GetHistoricalCandlesAsync(string symbol, DateOnly tradingDate, CancellationToken cancellationToken = default)
    {
        throw new FubonAdapterUnavailableException();
    }
}
