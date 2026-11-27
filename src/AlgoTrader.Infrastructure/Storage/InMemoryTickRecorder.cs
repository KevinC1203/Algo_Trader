using AlgoTrader.Application.Abstractions;
using AlgoTrader.Domain.Market;

namespace AlgoTrader.Infrastructure.Storage;

public sealed class InMemoryTickRecorder : ITickRecorder
{
    private readonly Lock _gate = new();
    private readonly List<Tick> _ticks = [];

    public void Record(Tick tick)
    {
        ArgumentNullException.ThrowIfNull(tick);
        lock (_gate)
        {
            if (tick.Serial is long serial && _ticks.Any(item => item.Symbol == tick.Symbol && item.Serial == serial))
            {
                return;
            }

            _ticks.Add(tick);
        }
    }

    public IReadOnlyList<Tick> Query(string symbol, DateTimeOffset from, DateTimeOffset to)
    {
        lock (_gate)
        {
            return _ticks
                .Where(t => t.Symbol == symbol && t.Timestamp >= from && t.Timestamp <= to)
                .OrderBy(t => t.Timestamp)
                .ToArray();
        }
    }

    public bool HasSerial(string symbol, long serial)
    {
        lock (_gate)
        {
            return _ticks.Any(tick => tick.Symbol == symbol && tick.Serial == serial);
        }
    }
}
