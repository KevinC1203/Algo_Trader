using AlgoTrader.Domain.Market;
using AlgoTrader.Domain.Trading;
using AlgoTrader.Domain.Backtest;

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
    IReadOnlyList<StrategySignal> Markers,
    IReadOnlyList<TradeRecord>? Trades = null,
    double? WinRate = null,
    double? MaxDrawdown = null,
    double? ClosedTradeNet = null,
    double? OpenPositionProfit = null)
{
    /// <summary>
    /// Closed-trade net plus the open-position mark. When the split is absent this is <see cref="ReportedNetProfit"/>.
    /// </summary>
    public double? NetIncludingOpen =>
        ClosedTradeNet is null && OpenPositionProfit is null
            ? ReportedNetProfit
            : (ClosedTradeNet ?? ReportedNetProfit ?? 0d) + (OpenPositionProfit ?? 0d);
}
