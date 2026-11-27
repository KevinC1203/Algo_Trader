using AlgoTrader.Application.Abstractions;
using AlgoTrader.Domain.Market;
using AlgoTrader.Infrastructure.SampleData;
using Microsoft.Extensions.Options;

namespace AlgoTrader.Infrastructure.FubonNeo;

/// <summary>
/// Fubon Neo API v2.5.0 port. Phase 0 serves the embedded TX sample and records
/// connection health plus the auto-backfill contract. Live login and the websocket
/// book are not opened from this process.
/// </summary>
public sealed class FubonNeoMarketDataProvider : IMarketDataProvider
{
    private readonly IBarRepository _repository;
    private readonly SampleMarketLibrary _samples;
    private readonly FubonNeoOptions _options;

    public FubonNeoMarketDataProvider(IBarRepository repository, SampleMarketLibrary samples, IOptions<FubonNeoOptions> options)
    {
        _repository = repository;
        _samples = samples;
        _options = options.Value;
    }

    public string Name => "Fubon Neo";

    public Task<ProviderHealth> GetHealthAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var live = string.Equals(_options.Mode, "Live", StringComparison.OrdinalIgnoreCase);
        var health = new ProviderHealth(
            Name,
            live ? ConnectionState.Degraded : ConnectionState.Connected,
            live
                ? $"Fubon Neo API {_options.ApiVersion} live mode is not wired in Phase 0. Historical calls still return the local sample."
                : $"Fubon Neo API {_options.ApiVersion} sample-data adapter. No brokerage session is open.",
            DateTimeOffset.UtcNow,
            AutoBackfillEnabled: true);
        return Task.FromResult(health);
    }

    public Task<IReadOnlyList<Bar>> GetHistoricalBarsAsync(HistoricalBarsRequest request, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var stored = _repository.Get(request.Key, request.From, request.To);
        return Task.FromResult(stored);
    }

    public async IAsyncEnumerable<MarketStreamEvent> StreamAsync(
        MarketStreamRequest request,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var health = await GetHealthAsync(cancellationToken);
        yield return new MarketStreamEvent("health", request.Key.Symbol, health.CheckedAt, null, health.Detail);
        var bars = _repository.Get(request.Key);
        if (bars.Count > 0)
        {
            var last = bars[^1];
            yield return new MarketStreamEvent("bar", request.Key.Symbol, last.Timestamp, last.Close, request.Key.Timeframe);
        }
    }

    public Task<BackfillResult> BackfillAsync(BackfillRequest request, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!_samples.Series.TryGetValue(request.Key, out var sample))
        {
            return Task.FromResult(new BackfillResult(0, request.Key));
        }

        var have = _repository.Get(request.Key, request.From, request.To).Select(b => b.Timestamp).ToHashSet();
        var missing = sample
            .Where(b => b.Timestamp >= request.From && b.Timestamp <= request.To && !have.Contains(b.Timestamp))
            .ToArray();
        if (missing.Length > 0)
        {
            _repository.Upsert(request.Key, missing);
        }

        return Task.FromResult(new BackfillResult(missing.Length, request.Key));
    }
}
