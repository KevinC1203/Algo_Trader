using AlgoTrader.Domain.Pricing;

namespace AlgoTrader.Domain.Trading;

public enum OrderAction
{
    Buy,
    Sell,
    SellShort,
    BuyToCover,
}

public enum OrderType
{
    Market,
    Stop,
    Limit,
    StopLimit,
}

/// <summary>
/// When a strategy order becomes working.
/// <see cref="NextBar"/> rests only on the following bar (PowerLanguage "next bar").
/// <see cref="ThisBarOnClose"/> fills at the current bar's close and is applied
/// before any next-bar market order from the same calculation.
/// </summary>
public enum OrderTiming
{
    NextBar,
    ThisBarOnClose,
}

public enum PositionSide
{
    Flat,
    Long,
    Short,
}

public enum SignalMarkerKind
{
    Entry,
    Exit,
}

public sealed record Order(
    string Id,
    string SignalName,
    OrderAction Action,
    OrderType Type,
    OrderTiming Timing,
    int Quantity,
    double? TriggerPrice,
    int CreatedOnBarIndex,
    DateTimeOffset CreatedAt)
{
    public int Quantity { get; init; } = Quantity > 0
        ? Quantity
        : throw new ArgumentOutOfRangeException(nameof(Quantity));
}

public sealed record Fill(
    string OrderId,
    string SignalName,
    OrderAction Action,
    DateTimeOffset Time,
    double Price,
    int Quantity,
    double Commission,
    int BarIndex,
    string? IntentId = null);

public sealed record Position(PositionSide Side, int Quantity, double AveragePrice)
{
    public static Position Flat { get; } = new(PositionSide.Flat, 0, 0);

    public int Quantity { get; init; } = Quantity >= 0
        ? Quantity
        : throw new ArgumentOutOfRangeException(nameof(Quantity));

    public bool IsFlat => Side == PositionSide.Flat || Quantity == 0;

    public int SignedQuantity => Side switch
    {
        PositionSide.Long => Quantity,
        PositionSide.Short => -Quantity,
        _ => 0,
    };
}

/// <summary>
/// Round-trip trade. Currency profit uses instrument point value.
/// <see cref="ProfitFraction"/> is profit / (entry price × point value × quantity),
/// the ratio behind MultiCharts 獲利(%). Multiply by 100 for the percent column.
/// </summary>
public sealed record TradeRecord(
    int TradeNumber,
    int EntryOrderNumber,
    int ExitOrderNumber,
    PositionSide Side,
    string EntrySignal,
    string ExitSignal,
    DateTimeOffset EntryTime,
    DateTimeOffset ExitTime,
    double EntryPrice,
    double ExitPrice,
    int Quantity,
    double Profit,
    double ProfitFraction,
    double CumulativeProfit,
    double MaxFavorableExcursion,
    double MaxAdverseExcursion);

/// <summary>
/// Chart marker produced by a fill. The desktop chart plots these on the bar
/// whose timestamp equals <see cref="Time"/>.
/// </summary>
public sealed record StrategySignal(
    string Name,
    SignalMarkerKind Kind,
    PositionSide Side,
    DateTimeOffset Time,
    double Price,
    int BarIndex);

/// <summary>
/// Protective stop and target that exist only on <see cref="ActiveOnBarIndex"/>.
/// MultiCharts <c>SetStopLoss</c> / <c>SetProfitTarget</c> are not resting orders:
/// if the study does not call them on a bar, they do not protect that bar.
/// </summary>
public sealed record BarScopedProtection
{
    public BarScopedProtection(int activeOnBarIndex, double? stopLossCurrency, double? profitTargetCurrency)
    {
        if (stopLossCurrency is < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(stopLossCurrency));
        }

        if (profitTargetCurrency is < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(profitTargetCurrency));
        }

        ActiveOnBarIndex = activeOnBarIndex;
        StopLossCurrency = stopLossCurrency;
        ProfitTargetCurrency = profitTargetCurrency;
    }

    public int ActiveOnBarIndex { get; init; }

    public double? StopLossCurrency { get; init; }

    public double? ProfitTargetCurrency { get; init; }

    public bool IsActiveOn(int barIndex) => barIndex == ActiveOnBarIndex;

    public bool HasOrder => StopLossCurrency is > 0 || ProfitTargetCurrency is > 0;
}

/// <summary>
/// Pyramiding. MultiCharts defaults to one entry per direction.
/// A second entry is ignored unless this is raised explicitly.
/// </summary>
public sealed record PyramidingSettings(int MaxEntriesPerDirection = 1)
{
    public int MaxEntriesPerDirection { get; init; } = MaxEntriesPerDirection >= 1
        ? MaxEntriesPerDirection
        : throw new ArgumentOutOfRangeException(nameof(MaxEntriesPerDirection), "MaxEntriesPerDirection must be at least 1.");
}

public static class TradeMath
{
    public static double ProfitCurrency(PositionSide side, double entryPrice, double exitPrice, int quantity, double pointValue)
    {
        var points = side switch
        {
            PositionSide.Long => exitPrice - entryPrice,
            PositionSide.Short => entryPrice - exitPrice,
            _ => 0d,
        };
        return points * pointValue * quantity;
    }

    /// <summary>MultiCharts 獲利(%) for a leg, already in percent units.</summary>
    public static double ProfitPercent(double profitCurrency, double entryPrice, double pointValue, int quantity)
    {
        var notional = entryPrice * pointValue * quantity;
        if (notional == 0)
        {
            return 0;
        }

        return profitCurrency / notional * 100d;
    }

    public static double RoundTrigger(double price, double tickSize) => PriceMath.RoundToTick(price, tickSize);
}
