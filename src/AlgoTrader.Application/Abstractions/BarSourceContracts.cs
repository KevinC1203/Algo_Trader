using AlgoTrader.Domain.Market;

namespace AlgoTrader.Application.Abstractions;

/// <summary>
/// One selectable bar file (or a multi-stream bundle) a backtest can run on.
/// </summary>
public sealed record BarSourceSummary(
    string Id,
    string Label,
    string Symbol,
    string Timeframe,
    int Bars,
    int Streams,
    string Origin);

/// <summary>
/// In-memory catalog of bar series used by imported-strategy backtests.
/// File discovery and MultiCharts parsing stay in infrastructure.
/// </summary>
public interface IBacktestBarLibrary
{
    IReadOnlyList<BarSourceSummary> List();

    MultiDataSeries Load(string sourceId);

    /// <summary>
    /// Adds <paramref name="stream"/> to <paramref name="id"/>, replacing a stream with the same index.
    /// A new source must start at Data1.
    /// </summary>
    BarSourceSummary UpsertStream(string id, string label, DataStream stream, string origin);

    /// <summary>Binds a strategy to a source. A null or blank id clears the selection.</summary>
    void Select(string strategyId, string? sourceId);

    string? SelectedSourceId(string strategyId);

    bool TryLoadSelection(string strategyId, out MultiDataSeries series);
}
