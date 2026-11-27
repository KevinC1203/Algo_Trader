using AlgoTrader.Domain.Market;

namespace AlgoTrader.Application.Market;

/// <summary>
/// Fubon's own continuous series does not adjust the roll gap. AlgoTrader keeps its own roll
/// table so a study can choose to remove that gap.
/// </summary>
public enum PriceAdjustment
{
    /// <summary>Leave the traded prices, including the roll jump.</summary>
    None,

    /// <summary>Shift older contracts so the newest contract keeps its traded prices.</summary>
    BackAdjust,

    /// <summary>Shift newer contracts so the oldest contract keeps its traded prices.</summary>
    ForwardAdjust,
}

/// <summary>
/// <paramref name="SessionDate"/> is the first session of the new contract.
/// <paramref name="Gap"/> is new-contract price minus old-contract price at the roll.
/// </summary>
public sealed record ContractRoll(DateOnly SessionDate, double Gap);

public static class ContinuousContractAdjuster
{
    public static IReadOnlyList<Bar> Adjust(IReadOnlyList<Bar> bars, IReadOnlyList<ContractRoll> rolls, PriceAdjustment mode)
    {
        ArgumentNullException.ThrowIfNull(bars);
        ArgumentNullException.ThrowIfNull(rolls);
        if (mode == PriceAdjustment.None || rolls.Count == 0)
        {
            return bars.ToArray();
        }

        var ordered = rolls.OrderBy(roll => roll.SessionDate).ToArray();
        return bars.Select(bar => Shift(bar, ShiftFor(bar.CalendarDate, ordered, mode))).ToArray();
    }

    private static double ShiftFor(DateOnly date, IReadOnlyList<ContractRoll> rolls, PriceAdjustment mode)
    {
        var shift = 0d;
        foreach (var roll in rolls)
        {
            if (mode == PriceAdjustment.BackAdjust && date < roll.SessionDate)
            {
                shift += roll.Gap;
            }
            else if (mode == PriceAdjustment.ForwardAdjust && date >= roll.SessionDate)
            {
                shift -= roll.Gap;
            }
        }

        return shift;
    }

    private static Bar Shift(Bar bar, double shift)
    {
        if (Math.Abs(shift) < 1e-12)
        {
            return bar;
        }

        return new Bar(
            bar.Timestamp,
            bar.Open + shift,
            bar.High + shift,
            bar.Low + shift,
            bar.Close + shift,
            bar.Volume);
    }
}
