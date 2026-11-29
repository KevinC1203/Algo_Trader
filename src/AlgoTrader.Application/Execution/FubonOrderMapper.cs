using AlgoTrader.Application.Abstractions;
using AlgoTrader.Domain.Trading;

namespace AlgoTrader.Application.Execution;

/// <summary>
/// Maps strategy <see cref="DesiredOrder"/> rows into Fubon Neo v2.5.0 futures semantics
/// (ROD/IOC/FOK, market/limit/stop, day/night) without referencing SDK types.
/// </summary>
public static class FubonOrderMapper
{
    public static BrokerOrderRequest Map(
        DesiredOrder desired,
        string symbol,
        BrokerSession session,
        TimeInForce timeInForce,
        string clientOrderId)
    {
        ArgumentNullException.ThrowIfNull(desired);
        if (string.IsNullOrWhiteSpace(symbol))
        {
            throw new ArgumentException("Symbol is required.", nameof(symbol));
        }

        if (string.IsNullOrWhiteSpace(clientOrderId))
        {
            throw new ArgumentException("Client order id is required.", nameof(clientOrderId));
        }

        var (limit, stop) = PriceLegs(desired.Type, desired.Price);
        return new BrokerOrderRequest(
            clientOrderId,
            symbol,
            desired.Action,
            desired.Type,
            desired.Quantity,
            limit,
            stop,
            timeInForce,
            session,
            desired.SignalName);
    }

    public static string DescribeSide(OrderAction action) => action switch
    {
        OrderAction.Buy or OrderAction.BuyToCover => "Buy",
        OrderAction.Sell or OrderAction.SellShort => "Sell",
        _ => throw new ArgumentOutOfRangeException(nameof(action)),
    };

    public static string DescribeTimeInForce(TimeInForce timeInForce) => timeInForce switch
    {
        TimeInForce.Rod => "ROD",
        TimeInForce.Ioc => "IOC",
        TimeInForce.Fok => "FOK",
        _ => throw new ArgumentOutOfRangeException(nameof(timeInForce)),
    };

    public static string DescribeSession(BrokerSession session) => session switch
    {
        BrokerSession.Day => "Day",
        BrokerSession.Night => "Night",
        _ => throw new ArgumentOutOfRangeException(nameof(session)),
    };

    private static (double? Limit, double? Stop) PriceLegs(OrderType type, double? price) => type switch
    {
        OrderType.Market => (null, null),
        OrderType.Limit => (price, null),
        OrderType.Stop => (null, price),
        OrderType.StopLimit => (price, price),
        _ => throw new ArgumentOutOfRangeException(nameof(type)),
    };
}