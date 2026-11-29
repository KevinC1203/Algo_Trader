using AlgoTrader.Domain.Market;
using AlgoTrader.Domain.Sessions;

namespace AlgoTrader.Application.Abstractions;

/// <summary>
/// Login port for the Fubon test environment. The adapter must not throw when
/// credentials or the SDK are absent; it reports that Kevin still has to verify a live login.
/// </summary>
public interface IFubonSession
{
    Task<FubonLoginResult> LoginAsync(CancellationToken cancellationToken = default);
}

public sealed record FubonLoginResult(bool CredentialsPresent, bool Authenticated, string Detail);

/// <summary>
/// One historical candle request. The downloader splits ranges so each call is under one year
/// and names the day or night session. Implementations speak domain bars, never SDK types.
/// </summary>
public interface IFubonHistoricalCandles
{
    Task<IReadOnlyList<Bar>> GetHistoricalCandlesAsync(
        string symbol,
        DateTimeOffset from,
        DateTimeOffset to,
        SessionPhase phase,
        CancellationToken cancellationToken = default);
}

public sealed record IntradayTrade(long Serial, DateTimeOffset Timestamp, double Price, double Size);

public sealed record IntradayTradePage(IReadOnlyList<IntradayTrade> Trades, string? NextCursor);

/// <summary>
/// Intraday recovery surface: today's 1-minute candles, paged trades, and the post-17:30 historical check.
/// </summary>
public interface IFubonIntradaySource
{
    Task<IReadOnlyList<Bar>> GetIntradayCandlesAsync(string symbol, DateOnly tradingDate, CancellationToken cancellationToken = default);

    Task<IntradayTradePage> GetIntradayTradesAsync(
        string symbol,
        DateOnly tradingDate,
        string? cursor,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<Bar>> GetHistoricalCandlesAsync(string symbol, DateOnly tradingDate, CancellationToken cancellationToken = default);
}

/// <summary>Raised by the adapter when a live Fubon call cannot be made.</summary>
public sealed class FubonAdapterUnavailableException : InvalidOperationException
{
    public FubonAdapterUnavailableException()
        : base("Fubon SDK is not linked. This call stays inside the adapter until Kevin verifies the live session.")
    {
    }
}
