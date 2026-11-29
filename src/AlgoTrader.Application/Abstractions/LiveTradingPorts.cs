using AlgoTrader.Domain.Trading;

namespace AlgoTrader.Application.Abstractions;

public sealed record PreTradeRiskLimits(
    int MaxOrderQuantity = 10,
    int MaxOpenPosition = 20,
    double MaxDailyLossCurrency = 50_000,
    double FatFingerTicks = 50,
    int MaxOrdersPerMinute = 30);

public sealed record RiskCheckContext(
    Position CurrentPosition,
    double DailyProfitCurrency,
    double ReferencePrice,
    double TickSize);

public sealed record RiskViolation(string Code, string Message);

public sealed record LiveTradingArmRequest(
    string Symbol,
    BrokerSession Session,
    TimeInForce DefaultTimeInForce,
    PreTradeRiskLimits? RiskLimits);

public sealed record LiveWorkingOrder(int WorkingId, string BrokerOrderId, DesiredOrder Spec);

public sealed record LiveApplyResult(
    IReadOnlyList<RiskViolation> Violations,
    IReadOnlyList<LiveWorkingOrder> Submitted,
    IReadOnlyList<(int WorkingId, DesiredOrder Spec)> Amended,
    IReadOnlyList<int> CancelledWorkingIds);

public sealed record LiveTradingSnapshot(
    bool Armed,
    string? Symbol,
    BrokerSession Session,
    TimeInForce DefaultTimeInForce,
    Position Theoretical,
    Position? Broker,
    PositionReconciliation? Reconciliation,
    IReadOnlyList<LiveWorkingOrder> Working,
    IReadOnlyList<RiskViolation> RecentViolations,
    double DailyProfitCurrency,
    bool FubonLinked);

/// <summary>Routes reconciled intents through risk checks to the broker port.</summary>
public interface ILiveTradingCoordinator
{
    LiveTradingSnapshot Snapshot { get; }

    Task<LiveTradingSnapshot> ArmAsync(LiveTradingArmRequest request, CancellationToken cancellationToken = default);

    Task<LiveTradingSnapshot> DisarmAsync(CancellationToken cancellationToken = default);

    Task<LiveTradingSnapshot> ApplyDesiredAsync(
        IReadOnlyList<DesiredOrder> desired,
        double referencePrice,
        CancellationToken cancellationToken = default);

    Task<LiveTradingSnapshot> RefreshBrokerPositionAsync(Position brokerPosition, CancellationToken cancellationToken = default);

    void OnBrokerEvent(BrokerExecutionEvent brokerEvent);
}

/// <summary>Reflection gateway for place, amend, and cancel. SDK types stay in Infrastructure.</summary>
public interface IFubonTradingClient
{
    bool IsLinked { get; }

    FubonTradeOutcome PlaceOrder(BrokerOrderRequest request, string account);

    FubonTradeOutcome CancelOrder(string brokerOrderId, string account);

    FubonTradeOutcome AmendOrder(string brokerOrderId, BrokerOrderRequest request, string account);
}

public sealed record FubonTradeOutcome(bool Linked, bool Success, string? BrokerOrderId, string? Message);

public interface IBrokerPositionSource
{
    Task<Position?> TryGetPositionAsync(string symbol, CancellationToken cancellationToken = default);
}