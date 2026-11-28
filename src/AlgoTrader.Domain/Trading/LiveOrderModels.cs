namespace AlgoTrader.Domain.Trading;

public enum TimeInForce
{
    Rod,
    Ioc,
    Fok,
}

/// <summary>Fubon day (日盤) vs night (夜盤) session flag on futures orders.</summary>
public enum BrokerSession
{
    Day,
    Night,
}

public enum BrokerEventKind
{
    Acknowledged,
    PartialFill,
    Filled,
    Rejected,
    Cancelled,
}

/// <summary>Broker-neutral live order payload produced from strategy desired orders.</summary>
public sealed record BrokerOrderRequest(
    string ClientOrderId,
    string Symbol,
    OrderAction Action,
    OrderType Type,
    int Quantity,
    double? LimitPrice,
    double? StopPrice,
    TimeInForce TimeInForce,
    BrokerSession Session,
    string SignalName);

public sealed record BrokerExecutionEvent(
    BrokerEventKind Kind,
    string ClientOrderId,
    string? BrokerOrderId,
    DateTimeOffset Time,
    double? FillPrice,
    int? FillQuantity,
    string? Message);