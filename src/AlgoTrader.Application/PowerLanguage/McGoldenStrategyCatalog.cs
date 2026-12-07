namespace AlgoTrader.Application.PowerLanguage;

/// <summary>
/// Profiles of the three MultiCharts studies supplied with the project.
/// They describe the language surface Phase 1 must cover. They are not runnable yet.
/// </summary>
public sealed record McStrategyProfile(
    string Id,
    string Name,
    string Symbol,
    string Compression,
    IReadOnlyList<string> DataStreams,
    bool UsesData2,
    bool UsesIntrabarPersist,
    bool UsesThisBarOnClose,
    bool UsesPerBarProtectiveOrder,
    bool TradesNightSession,
    double FullReportNetProfit,
    int FullReportTrades,
    string Notes,
    double? ClosedTradeNetProfit = null,
    double? OpenPositionProfit = null);

public static class McGoldenStrategyCatalog
{
    public static IReadOnlyList<McStrategyProfile> All { get; } =
    [
        new(
            "ob",
            "OB",
            "TX~",
            "14 min",
            ["Data1 TX 14 min"],
            UsesData2: false,
            UsesIntrabarPersist: false,
            UsesThisBarOnClose: false,
            UsesPerBarProtectiveOrder: true,
            TradesNightSession: false,
            FullReportNetProfit: 1_684_400d,
            FullReportTrades: 35,
            Notes: "Session filter 09:00–13:30. HighD/LowD over 18 calendar days. Entries are next-bar stop orders named Lin1..Lin6 and Sin5..Sin8. SetStopLoss(AvgTrueRange(21) * 3.5 * 200) is inside `if time < 1330`, so the stop exists only on bars where that line runs.",
            ClosedTradeNetProfit: 1_684_400d,
            OpenPositionProfit: 0d),
        new(
            "tx-sx",
            "TX_SX",
            "TX~",
            "5 min",
            ["Data1 TX 5 min"],
            UsesData2: false,
            UsesIntrabarPersist: false,
            UsesThisBarOnClose: false,
            UsesPerBarProtectiveOrder: true,
            TradesNightSession: false,
            FullReportNetProfit: 484_600d,
            FullReportTrades: 22,
            Notes: "Short stop S2 between 09:45 and 13:00 when ExitsToday is 0. Uses HighD(1) and CloseD2(1) (a custom function, not a second data stream in the header). SetProfitTarget is recomputed from open position profit every bar. Exits are next-bar stops named STP and Trail.",
            ClosedTradeNetProfit: 484_600d,
            OpenPositionProfit: 0d),
        new(
            "tx-ekel14",
            "TX_EKel14",
            "TX~",
            "14 min",
            ["Data1 TX 14 min", "Data2 TX 56 min"],
            UsesData2: true,
            UsesIntrabarPersist: true,
            UsesThisBarOnClose: true,
            UsesPerBarProtectiveOrder: false,
            TradesNightSession: true,
            FullReportNetProfit: -1_788_200d,
            FullReportTrades: 61,
            Notes: "Data2 Keltner and averages are read with `close of data2`. `var: intrabarpersist preMP` remembers market position across intrabar updates. Cover uses `this bar on close`. Fills occur in the night session (for example 20:18, 23:48, 02:48). Contract size switches between 1 and 2 from the previous trade, which is sizing rather than MaxEntriesPerDirection pyramiding. Trade 61 is still open (−3,852,800). Closed-trade net is +2,064,600. The −1,788,200 full-report net adds that open position to the closed trades. MC and PL2CS compare the closed-trade net.",
            ClosedTradeNetProfit: 2_064_600d,
            OpenPositionProfit: -3_852_800d),
    ];

    public static McStrategyProfile Require(string id) =>
        All.FirstOrDefault(s => s.Id.Equals(id, StringComparison.OrdinalIgnoreCase))
        ?? throw new KeyNotFoundException($"Unknown MultiCharts profile '{id}'.");
}
