using AlgoTrader.Application.Abstractions;
using AlgoTrader.Domain.Market;

namespace AlgoTrader.Application.Market;

/// <summary>
/// Holds uploaded and discovered bar series and the strategy → source selection.
/// </summary>
public sealed class BacktestBarLibrary : IBacktestBarLibrary
{
    private readonly Dictionary<string, Entry> _sources = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _selection = new(StringComparer.OrdinalIgnoreCase);
    private readonly Lock _gate = new();

    public IReadOnlyList<BarSourceSummary> List()
    {
        lock (_gate)
        {
            return _sources.Values
                .OrderBy(entry => entry.Id, StringComparer.OrdinalIgnoreCase)
                .Select(entry => entry.ToSummary())
                .ToArray();
        }
    }

    public MultiDataSeries Load(string sourceId)
    {
        lock (_gate)
        {
            return Find(sourceId).Series;
        }
    }

    public BarSourceSummary UpsertStream(string id, string label, DataStream stream, string origin)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        ArgumentException.ThrowIfNullOrWhiteSpace(label);
        ArgumentException.ThrowIfNullOrWhiteSpace(origin);
        ArgumentNullException.ThrowIfNull(stream);

        lock (_gate)
        {
            if (!_sources.TryGetValue(id, out var existing))
            {
                if (stream.Index != 1)
                {
                    throw new ArgumentException($"Bar source '{id}' needs Data1 before Data{stream.Index}.");
                }

                var created = new Entry(id, label, new MultiDataSeries([stream]), origin);
                _sources[id] = created;
                return created.ToSummary();
            }

            var streams = existing.Series.Streams.Where(item => item.Index != stream.Index).Append(stream).ToArray();
            var updated = existing with { Label = label, Series = new MultiDataSeries(streams), Origin = origin };
            _sources[id] = updated;
            return updated.ToSummary();
        }
    }

    public void Select(string strategyId, string? sourceId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(strategyId);
        lock (_gate)
        {
            if (string.IsNullOrWhiteSpace(sourceId))
            {
                _selection.Remove(strategyId);
                return;
            }

            _ = Find(sourceId);
            _selection[strategyId] = sourceId;
        }
    }

    public string? SelectedSourceId(string strategyId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(strategyId);
        lock (_gate)
        {
            return _selection.TryGetValue(strategyId, out var sourceId) ? sourceId : null;
        }
    }

    public bool TryLoadSelection(string strategyId, out MultiDataSeries series)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(strategyId);
        lock (_gate)
        {
            if (_selection.TryGetValue(strategyId, out var sourceId) && _sources.TryGetValue(sourceId, out var entry))
            {
                series = entry.Series;
                return true;
            }
        }

        series = null!;
        return false;
    }

    private Entry Find(string sourceId)
    {
        if (string.IsNullOrWhiteSpace(sourceId) || !_sources.TryGetValue(sourceId, out var entry))
        {
            throw new KeyNotFoundException($"Unknown bar source '{sourceId}'.");
        }

        return entry;
    }

    private sealed record Entry(string Id, string Label, MultiDataSeries Series, string Origin)
    {
        public BarSourceSummary ToSummary() => new(
            Id,
            Label,
            Series.Primary.Instrument.Symbol,
            Series.Primary.Timeframe.Label,
            Series.Primary.Bars.Count,
            Series.Streams.Count,
            Origin);
    }
}
