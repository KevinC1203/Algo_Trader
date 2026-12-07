using AlgoTrader.Domain.Market;
using AlgoTrader.Domain.Trading;

namespace AlgoTrader.Application.Abstractions;

/// <summary>What the strategy wants working after this evaluation. Orders that are not repeated are cancelled.</summary>
public sealed record DesiredOrder(
    string SignalName,
    OrderAction Action,
    OrderType Type,
    OrderTiming Timing,
    int Quantity,
    double? Price,
    string? IntentId = null);

public enum IntentChange
{
    Submit,
    Amend,
    Cancel,
}

public sealed record OrderIntent(IntentChange Change, int? WorkingId, DesiredOrder Order);

public sealed class WorkingOrder
{
    public required int Id { get; init; }

    public required DesiredOrder Spec { get; set; }
}

/// <summary>
/// Backtest and live share this port. The bar-close engine and the event engine
/// talk to a venue; the Fubon SDK stays behind a later adapter.
/// </summary>
public interface IExecutionVenue
{
    string Name { get; }

    Position Position { get; }

    IReadOnlyList<WorkingOrder> Working { get; }

    IReadOnlyList<TradeRecord> Trades { get; }

    IReadOnlyList<StrategySignal> Markers { get; }

    void ApplyIntents(IReadOnlyList<OrderIntent> intents, DateTimeOffset time, int barIndex);

    /// <summary>Traditional next-bar touch against one bar. Unfilled orders stay working.</summary>
    void ProcessBar(Bar bar, int barIndex);

    /// <summary>IOG step from <paramref name="previous"/> to <paramref name="price"/>.</summary>
    void ProcessPrice(double? previous, double price, DateTimeOffset time, int barIndex);

    void FillAtClose(IReadOnlyList<DesiredOrder> orders, Bar bar, int barIndex);

    /// <summary>Bar-scoped stop and target. A stop fills before a target when both are touched.</summary>
    void ProcessProtection(Bar bar, int barIndex, double? stopLossCurrency, double? profitTargetCurrency);
}

public interface IOptimizationResultWriter
{
    void Append(ResearchTrial trial);

    IReadOnlyList<ResearchTrial> ReadAll();
}

public interface ITradeListStore
{
    void Write(string strategy, IReadOnlyList<TradeRecord> trades);

    IReadOnlyList<StoredTrade> Read();
}

public sealed record StoredTrade(string Strategy, TradeRecord Trade);

public sealed record ResearchTrial(
    IReadOnlyDictionary<string, double> Parameters,
    double NetProfit,
    double MaxDrawdown,
    double Score,
    int TradeCount);
