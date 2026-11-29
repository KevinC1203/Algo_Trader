using AlgoTrader.Domain.Trading;

namespace AlgoTrader.Application.Abstractions;

public sealed record OrderTicket(string OrderId, Order Order, DateTimeOffset AcceptedAt);

public interface IOrderExecutionService
{
    Task<OrderTicket> SubmitAsync(Order order, CancellationToken cancellationToken = default);

    Task CancelAsync(string orderId, CancellationToken cancellationToken = default);

    Task<OrderTicket> AmendAsync(string orderId, Order order, CancellationToken cancellationToken = default);

    IReadOnlyList<OrderTicket> OpenOrders { get; }

    IReadOnlyList<Fill> RecentFills { get; }
}

public sealed record PositionReconciliation(
    Position Theoretical,
    Position Broker,
    int QuantityDelta,
    bool InSync,
    string Detail);

/// <summary>Compares the strategy's theoretical position with the broker's actual position.</summary>
public interface IPositionSynchronizer
{
    PositionReconciliation Reconcile(Position theoretical, Position broker);
}

public sealed record Notification(string Title, string Body, DateTimeOffset Timestamp, string Severity);

public interface INotificationService
{
    string ChannelName { get; }

    Task NotifyAsync(Notification notification, CancellationToken cancellationToken = default);
}

/// <summary>
/// Access context for the Tailscale read-only monitor. The server fills this from
/// the HTTP request; policies stay free of ASP.NET types.
/// </summary>
public sealed record MonitorAccessContext(
    string Method,
    string Path,
    IReadOnlyDictionary<string, string> Headers,
    bool ForceReadOnly);

public interface IMonitorAccessPolicy
{
    bool IsReadOnly(MonitorAccessContext context);
}
