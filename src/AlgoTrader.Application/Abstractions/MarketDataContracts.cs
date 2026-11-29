using AlgoTrader.Domain.Market;

namespace AlgoTrader.Application.Abstractions;

public enum ConnectionState
{
    Disconnected,
    Connecting,
    Connected,
    Degraded,
}

public sealed record ProviderHealth(
    string Provider,
    ConnectionState State,
    string Detail,
    DateTimeOffset CheckedAt,
    bool AutoBackfillEnabled);

public sealed record BarSeriesKey(string Symbol, string Timeframe)
{
    public string Symbol { get; init; } = string.IsNullOrWhiteSpace(Symbol)
        ? throw new ArgumentException("Symbol is required.", nameof(Symbol))
        : Symbol.Trim();

    public string Timeframe { get; init; } = string.IsNullOrWhiteSpace(Timeframe)
        ? throw new ArgumentException("Timeframe is required.", nameof(Timeframe))
        : Timeframe.Trim();
}

public sealed record HistoricalBarsRequest(BarSeriesKey Key, DateTimeOffset? From, DateTimeOffset? To);

public sealed record MarketStreamRequest(BarSeriesKey Key);

public sealed record MarketStreamEvent(string Kind, string Symbol, DateTimeOffset Time, double? Price, string Detail);

public sealed record BackfillRequest(BarSeriesKey Key, DateTimeOffset From, DateTimeOffset To);

public sealed record BackfillResult(int BarsInserted, BarSeriesKey Key);

/// <summary>
/// Broker market-data port. The Phase 0 adapter is Fubon Neo API v2.5.0 in sample mode.
/// Live login, historical download, and the websocket book stay behind this interface.
/// </summary>
public interface IMarketDataProvider
{
    string Name { get; }

    Task<ProviderHealth> GetHealthAsync(CancellationToken cancellationToken = default);

    Task<IReadOnlyList<Bar>> GetHistoricalBarsAsync(HistoricalBarsRequest request, CancellationToken cancellationToken = default);

    IAsyncEnumerable<MarketStreamEvent> StreamAsync(MarketStreamRequest request, CancellationToken cancellationToken = default);

    /// <summary>
    /// Fills gaps in local storage from the provider's own history.
    /// Called on reconnect and whenever the bar repository is missing bars in range.
    /// </summary>
    Task<BackfillResult> BackfillAsync(BackfillRequest request, CancellationToken cancellationToken = default);
}

public interface IBarRepository
{
    void Upsert(BarSeriesKey key, IReadOnlyList<Bar> bars);

    /// <summary>Replaces the stored series. Pass an empty list to clear it.</summary>
    void Replace(BarSeriesKey key, IReadOnlyList<Bar> bars);

    IReadOnlyList<Bar> Get(BarSeriesKey key, DateTimeOffset? from = null, DateTimeOffset? to = null);

    IReadOnlyList<BarSeriesKey> List();
}

public interface ITickRecorder
{
    /// <summary>Appends a print. A non-null <see cref="Tick.Serial"/> that is already stored is ignored.</summary>
    void Record(Tick tick);

    IReadOnlyList<Tick> Query(string symbol, DateTimeOffset from, DateTimeOffset to);

    bool HasSerial(string symbol, long serial);
}
