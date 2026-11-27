using AlgoTrader.Application.Abstractions;

namespace AlgoTrader.Application.Execution;

/// <summary>
/// Desired-state order book. An order the strategy does not send again is cancelled,
/// which is the MultiCharts rule that a resting order dies when the study stops repeating it.
/// A repeated order with a new price or size is an amend. Anything else is unchanged.
/// </summary>
public static class OrderIntentReconciler
{
    public static IReadOnlyList<OrderIntent> Diff(IReadOnlyList<WorkingOrder> working, IReadOnlyList<DesiredOrder> desired)
    {
        ArgumentNullException.ThrowIfNull(working);
        ArgumentNullException.ThrowIfNull(desired);
        var claimed = new HashSet<int>();
        var intents = new List<OrderIntent>();
        foreach (var want in desired)
        {
            var match = working.FirstOrDefault(order => !claimed.Contains(order.Id) && SameIdentity(order.Spec, want));
            if (match is null)
            {
                intents.Add(new OrderIntent(IntentChange.Submit, null, want));
                continue;
            }

            claimed.Add(match.Id);
            if (match.Spec.Quantity != want.Quantity || !SamePrice(match.Spec.Price, want.Price))
            {
                intents.Add(new OrderIntent(IntentChange.Amend, match.Id, want));
            }
        }

        foreach (var order in working)
        {
            if (!claimed.Contains(order.Id))
            {
                intents.Add(new OrderIntent(IntentChange.Cancel, order.Id, order.Spec));
            }
        }

        return intents;
    }

    public static bool SameIdentity(DesiredOrder left, DesiredOrder right) =>
        left.SignalName == right.SignalName
        && left.Action == right.Action
        && left.Type == right.Type
        && left.Timing == right.Timing;

    private static bool SamePrice(double? left, double? right)
    {
        if (left is null || right is null)
        {
            return left is null && right is null;
        }

        return Math.Abs(left.Value - right.Value) <= 1e-9;
    }
}
