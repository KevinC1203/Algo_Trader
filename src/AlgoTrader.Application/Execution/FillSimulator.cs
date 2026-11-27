using AlgoTrader.Application.Abstractions;
using AlgoTrader.Domain.Market;
using AlgoTrader.Domain.Trading;

namespace AlgoTrader.Application.Execution;

public readonly record struct SimulatedFill(bool Filled, double Price);

/// <summary>
/// Traditional touch fills. A gap through the trigger fills at the open (or the print).
/// Buy stops and buy limits are mirrored for sells.
/// </summary>
public static class FillSimulator
{
    public static SimulatedFill OnBar(DesiredOrder order, Bar bar)
    {
        ArgumentNullException.ThrowIfNull(order);
        ArgumentNullException.ThrowIfNull(bar);
        return order.Type switch
        {
            OrderType.Market => new SimulatedFill(true, bar.Open),
            OrderType.Stop => Stop(order.Action, bar.Open, bar.High, bar.Low, order.Price!.Value),
            OrderType.Limit => Limit(order.Action, bar.Open, bar.High, bar.Low, order.Price!.Value),
            _ => default,
        };
    }

    public static SimulatedFill OnStep(DesiredOrder order, double? previous, double price)
    {
        ArgumentNullException.ThrowIfNull(order);
        return order.Type switch
        {
            OrderType.Market => new SimulatedFill(true, price),
            OrderType.Stop => CrossStop(order.Action, previous, price, order.Price!.Value),
            OrderType.Limit => CrossLimit(order.Action, previous, price, order.Price!.Value),
            _ => default,
        };
    }

    public static bool TryProtection(
        PositionSide side,
        Bar bar,
        double? stopPrice,
        double? targetPrice,
        out double price,
        out string reason)
    {
        price = 0;
        reason = string.Empty;
        if (stopPrice is double stop && Adverse(side, bar, stop))
        {
            price = side == PositionSide.Long
                ? bar.Open <= stop ? bar.Open : stop
                : bar.Open >= stop ? bar.Open : stop;
            reason = "Stop Loss";
            return true;
        }

        if (targetPrice is double target && Favorable(side, bar, target))
        {
            price = side == PositionSide.Long
                ? bar.Open >= target ? bar.Open : target
                : bar.Open <= target ? bar.Open : target;
            reason = "Profit Target";
            return true;
        }

        return false;
    }

    private static SimulatedFill Stop(OrderAction action, double open, double high, double low, double trigger)
    {
        var buying = IsBuy(action);
        if (buying)
        {
            if (open >= trigger)
            {
                return new SimulatedFill(true, open);
            }

            if (high >= trigger)
            {
                return new SimulatedFill(true, trigger);
            }
        }
        else
        {
            if (open <= trigger)
            {
                return new SimulatedFill(true, open);
            }

            if (low <= trigger)
            {
                return new SimulatedFill(true, trigger);
            }
        }

        return default;
    }

    private static SimulatedFill Limit(OrderAction action, double open, double high, double low, double trigger)
    {
        var buying = IsBuy(action);
        if (buying)
        {
            if (open <= trigger)
            {
                return new SimulatedFill(true, open);
            }

            if (low <= trigger)
            {
                return new SimulatedFill(true, trigger);
            }
        }
        else
        {
            if (open >= trigger)
            {
                return new SimulatedFill(true, open);
            }

            if (high >= trigger)
            {
                return new SimulatedFill(true, trigger);
            }
        }

        return default;
    }

    private static SimulatedFill CrossStop(OrderAction action, double? previous, double price, double trigger)
    {
        var buying = IsBuy(action);
        var prev = previous ?? (buying ? trigger - 1 : trigger + 1);
        if (buying)
        {
            if (prev >= trigger)
            {
                return new SimulatedFill(true, price);
            }

            if (price >= trigger)
            {
                return new SimulatedFill(true, trigger);
            }
        }
        else
        {
            if (prev <= trigger)
            {
                return new SimulatedFill(true, price);
            }

            if (price <= trigger)
            {
                return new SimulatedFill(true, trigger);
            }
        }

        return default;
    }

    private static SimulatedFill CrossLimit(OrderAction action, double? previous, double price, double trigger)
    {
        var buying = IsBuy(action);
        var prev = previous ?? (buying ? trigger + 1 : trigger - 1);
        if (buying)
        {
            if (prev <= trigger)
            {
                return new SimulatedFill(true, price);
            }

            if (price <= trigger)
            {
                return new SimulatedFill(true, trigger);
            }
        }
        else
        {
            if (prev >= trigger)
            {
                return new SimulatedFill(true, price);
            }

            if (price >= trigger)
            {
                return new SimulatedFill(true, trigger);
            }
        }

        return default;
    }

    private static bool Adverse(PositionSide side, Bar bar, double stop) =>
        side == PositionSide.Long ? bar.Open <= stop || bar.Low <= stop : bar.Open >= stop || bar.High >= stop;

    private static bool Favorable(PositionSide side, Bar bar, double target) =>
        side == PositionSide.Long ? bar.Open >= target || bar.High >= target : bar.Open <= target || bar.Low <= target;

    private static bool IsBuy(OrderAction action) => action is OrderAction.Buy or OrderAction.BuyToCover;
}
