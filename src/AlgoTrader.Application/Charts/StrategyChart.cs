using AlgoTrader.Domain.Market;
using AlgoTrader.Domain.Trading;

namespace AlgoTrader.Application.Charts;

/// <summary>
/// One sidebar entry and the bars/markers the chart shows when it is selected.
/// </summary>
public sealed record StrategyChart(
    string Id,
    string Name,
    string Symbol,
    string Timeframe,
    string Engine,
    string Status,
    string Description,
    double? ReportedNetProfit,
    int? ReportedTradeCount,
    string WindowNote,
    IReadOnlyList<Bar> Bars,
    IReadOnlyList<StrategySignal> Markers);
