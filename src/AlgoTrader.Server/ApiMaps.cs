using AlgoTrader.Application.Charts;
using AlgoTrader.Domain.Market;
using AlgoTrader.Domain.Trading;

namespace AlgoTrader.Server;

public sealed record StrategySummary(
    string Id,
    string Name,
    string Symbol,
    string Timeframe,
    string Engine,
    string Status,
    string Description,
    double? NetProfit,
    int? TradeCount,
    string WindowNote)
{
    public static StrategySummary From(StrategyChart chart) => new(
        chart.Id,
        chart.Name,
        chart.Symbol,
        chart.Timeframe,
        chart.Engine,
        chart.Status,
        chart.Description,
        chart.ReportedNetProfit,
        chart.ReportedTradeCount,
        chart.WindowNote);
}

public sealed record StrategyDetails(
    string Id,
    string Name,
    string Symbol,
    string Timeframe,
    string Engine,
    string Status,
    string Description,
    double? NetProfit,
    int? TradeCount,
    string WindowNote,
    IReadOnlyList<BarDto> Bars,
    IReadOnlyList<MarkerDto> Markers)
{
    public static StrategyDetails From(StrategyChart chart) => new(
        chart.Id,
        chart.Name,
        chart.Symbol,
        chart.Timeframe,
        chart.Engine,
        chart.Status,
        chart.Description,
        chart.ReportedNetProfit,
        chart.ReportedTradeCount,
        chart.WindowNote,
        chart.Bars.Select(ApiMaps.Bar).ToArray(),
        chart.Markers.Select(ApiMaps.Marker).ToArray());
}

public sealed record BarDto(long Time, double Open, double High, double Low, double Close, double Volume);

public sealed record MarkerDto(string Name, string Kind, string Side, long Time, double Price);

public static class ApiMaps
{
    public static BarDto Bar(Bar bar) => new(
        bar.Timestamp.ToUnixTimeSeconds(),
        bar.Open,
        bar.High,
        bar.Low,
        bar.Close,
        bar.Volume);

    public static MarkerDto Marker(StrategySignal signal) => new(
        signal.Name,
        signal.Kind == SignalMarkerKind.Entry ? "entry" : "exit",
        signal.Side switch
        {
            PositionSide.Long => "long",
            PositionSide.Short => "short",
            _ => "flat",
        },
        signal.Time.ToUnixTimeSeconds(),
        signal.Price);
}
