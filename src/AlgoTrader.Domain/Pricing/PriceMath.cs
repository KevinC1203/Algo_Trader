using System.Globalization;

namespace AlgoTrader.Domain.Pricing;

/// <summary>
/// Price and indicator math for AlgoTrader. Every value is double (float64).
/// float32 is intentionally absent: a float32 ATR stop drifted by one TX point
/// against Kevin's MultiCharts results, and TX futures tick in whole points.
/// </summary>
public static class PriceMath
{
    public static double RequireFinite(double value, string name)
    {
        if (!double.IsFinite(value))
        {
            throw new ArgumentOutOfRangeException(name, value, "Value must be a finite double.");
        }

        return value;
    }

    public static double RequirePositive(double value, string name)
    {
        RequireFinite(value, name);
        if (value <= 0)
        {
            throw new ArgumentOutOfRangeException(name, value, "Value must be positive.");
        }

        return value;
    }

    /// <summary>
    /// Rounds <paramref name="price"/> to the nearest tick.
    /// Midpoints move away from zero so a .5 tick does not depend on banker's rounding.
    /// </summary>
    public static double RoundToTick(double price, double tickSize)
    {
        RequireFinite(price, nameof(price));
        RequirePositive(tickSize, nameof(tickSize));

        var priceDec = ToDecimal(price);
        var tickDec = ToDecimal(tickSize);
        var steps = decimal.Round(priceDec / tickDec, 0, MidpointRounding.AwayFromZero);
        return (double)(steps * tickDec);
    }

    public static bool IsOnTick(double price, double tickSize)
    {
        var rounded = RoundToTick(price, tickSize);
        return Math.Abs(rounded - price) <= tickSize * 1e-9;
    }

    /// <summary>
    /// Converts a currency stop or target (MultiCharts <c>SetStopLoss</c> / <c>SetProfitTarget</c>)
    /// into a point distance using the instrument point value.
    /// </summary>
    public static double CurrencyToPoints(double amountCurrency, double pointValue, int quantity)
    {
        RequireFinite(amountCurrency, nameof(amountCurrency));
        RequirePositive(pointValue, nameof(pointValue));
        if (quantity <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(quantity));
        }

        return amountCurrency / (pointValue * quantity);
    }

    private static decimal ToDecimal(double value)
    {
        // Round-trip through a trimmed decimal string so a tick of 0.01
        // stays 0.01 rather than the raw binary expansion of the double.
        var text = value.ToString("0.############################", CultureInfo.InvariantCulture);
        return decimal.Parse(text, CultureInfo.InvariantCulture);
    }
}
