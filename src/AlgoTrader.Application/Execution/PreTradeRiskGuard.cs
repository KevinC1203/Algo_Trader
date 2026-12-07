using AlgoTrader.Application.Abstractions;
using AlgoTrader.Domain.Trading;

namespace AlgoTrader.Application.Execution;

/// <summary>
/// Pre-trade checks before an intent reaches the broker: size, position cap, daily loss,
/// fat-finger price collar, and a rolling order-rate limiter.
/// </summary>
public sealed class PreTradeRiskGuard
{
    private readonly Lock _gate = new();
    private readonly Queue<DateTimeOffset> _recentSubmits = new();
    private PreTradeRiskLimits _limits = new();

    public PreTradeRiskLimits Limits
    {
        get
        {
            lock (_gate)
            {
                return _limits;
            }
        }
    }

    public void Configure(PreTradeRiskLimits limits)
    {
        ArgumentNullException.ThrowIfNull(limits);
        lock (_gate)
        {
            _limits = limits;
        }
    }

    public IReadOnlyList<RiskViolation> ValidateSubmit(DesiredOrder order, RiskCheckContext context, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(order);
        ArgumentNullException.ThrowIfNull(context);
        var limits = Limits;
        var violations = new List<RiskViolation>();

        if (order.Quantity <= 0 || order.Quantity > limits.MaxOrderQuantity)
        {
            violations.Add(new RiskViolation("max_order_qty", $"Quantity {order.Quantity} exceeds max {limits.MaxOrderQuantity}."));
        }

        var signedDelta = SignedDelta(order.Action, order.Quantity);
        var projected = context.CurrentPosition.SignedQuantity + signedDelta;
        if (Math.Abs(projected) > limits.MaxOpenPosition)
        {
            violations.Add(new RiskViolation(
                "max_position",
                $"Projected position {projected} exceeds max {limits.MaxOpenPosition}."));
        }

        if (context.DailyProfitCurrency <= -limits.MaxDailyLossCurrency)
        {
            violations.Add(new RiskViolation(
                "daily_loss",
                $"Daily loss {-context.DailyProfitCurrency:0} reached limit {limits.MaxDailyLossCurrency:0}."));
        }

        if (order.Price is double price && context.TickSize > 0)
        {
            var ticks = Math.Abs(price - context.ReferencePrice) / context.TickSize;
            if (ticks > limits.FatFingerTicks)
            {
                violations.Add(new RiskViolation(
                    "fat_finger",
                    $"Price {price} is {ticks:0.#} ticks from reference {context.ReferencePrice} (limit {limits.FatFingerTicks})."));
            }
        }

        lock (_gate)
        {
            while (_recentSubmits.Count > 0 && now - _recentSubmits.Peek() > TimeSpan.FromMinutes(1))
            {
                _recentSubmits.Dequeue();
            }

            if (_recentSubmits.Count >= limits.MaxOrdersPerMinute)
            {
                violations.Add(new RiskViolation(
                    "rate_limit",
                    $"More than {limits.MaxOrdersPerMinute} orders in the last minute."));
            }
        }

        return violations;
    }

    public void ResetRateWindow()
    {
        lock (_gate)
        {
            _recentSubmits.Clear();
        }
    }

    public void RecordSubmit(DateTimeOffset now)
    {
        lock (_gate)
        {
            _recentSubmits.Enqueue(now);
        }
    }

    private static int SignedDelta(OrderAction action, int quantity) => action switch
    {
        OrderAction.Buy => quantity,
        OrderAction.BuyToCover => quantity,
        OrderAction.Sell => -quantity,
        OrderAction.SellShort => -quantity,
        _ => 0,
    };
}