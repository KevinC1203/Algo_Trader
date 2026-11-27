using AlgoTrader.Application.Abstractions;
using AlgoTrader.Domain.Market;

namespace AlgoTrader.Infrastructure.Storage;

public sealed class InMemoryBarRepository : IBarRepository
{
    private readonly Lock _gate = new();
    private readonly Dictionary<BarSeriesKey, List<Bar>> _series = [];

    public void Upsert(BarSeriesKey key, IReadOnlyList<Bar> bars)
    {
        ArgumentNullException.ThrowIfNull(bars);
        lock (_gate)
        {
            if (!_series.TryGetValue(key, out var existing))
            {
                existing = [];
                _series[key] = existing;
            }

            var byTime = existing.ToDictionary(b => b.Timestamp);
            foreach (var bar in bars)
            {
                byTime[bar.Timestamp] = bar;
            }

            _series[key] = byTime.Values.OrderBy(b => b.Timestamp).ToList();
        }
    }

    public void Replace(BarSeriesKey key, IReadOnlyList<Bar> bars)
    {
        ArgumentNullException.ThrowIfNull(bars);
        lock (_gate)
        {
            _series[key] = bars.OrderBy(b => b.Timestamp).ToList();
        }
    }

    public IReadOnlyList<Bar> Get(BarSeriesKey key, DateTimeOffset? from = null, DateTimeOffset? to = null)
    {
        lock (_gate)
        {
            if (!_series.TryGetValue(key, out var bars))
            {
                return [];
            }

            return bars.Where(b =>
                    (from is null || b.Timestamp >= from) &&
                    (to is null || b.Timestamp <= to))
                .ToArray();
        }
    }

    public IReadOnlyList<BarSeriesKey> List()
    {
        lock (_gate)
        {
            return _series.Keys.ToArray();
        }
    }
}
