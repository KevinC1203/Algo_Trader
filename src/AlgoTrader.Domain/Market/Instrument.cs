using AlgoTrader.Domain.Pricing;

namespace AlgoTrader.Domain.Market;

public enum InstrumentKind
{
    Futures,
    Options,
    Stock,
}

public enum OptionRight
{
    Call,
    Put,
}

/// <summary>
/// Tradable instrument. Futures and options are first-class; stocks use the same
/// tick-size and point-value fields so later asset classes do not fork the model.
/// </summary>
public sealed record Instrument(
    string Symbol,
    string DisplayName,
    InstrumentKind Kind,
    double TickSize,
    double PointValue,
    string Currency,
    string Exchange,
    string? Underlying = null,
    double? Strike = null,
    DateOnly? Expiry = null,
    OptionRight? Right = null)
{
    public string Symbol { get; init; } = RequireText(Symbol, nameof(Symbol));
    public string DisplayName { get; init; } = RequireText(DisplayName, nameof(DisplayName));
    public double TickSize { get; init; } = PriceMath.RequirePositive(TickSize, nameof(TickSize));
    public double PointValue { get; init; } = PriceMath.RequirePositive(PointValue, nameof(PointValue));
    public string Currency { get; init; } = RequireText(Currency, nameof(Currency));
    public string Exchange { get; init; } = RequireText(Exchange, nameof(Exchange));

    /// <summary>
    /// TAIFEX Taiwan capitalization-weighted index futures, continuous symbol as
    /// exported by MultiCharts (<c>TX~</c>). Tick is 1 index point. Point value is
    /// 200 TWD, matching the performance-report setting 每點的契約價值.
    /// </summary>
    public static Instrument TaiwanIndexFutures { get; } = new(
        "TX~",
        "TAIFEX Taiwan Index Futures (continuous)",
        InstrumentKind.Futures,
        TickSize: 1d,
        PointValue: 200d,
        Currency: "TWD",
        Exchange: "TAIFEX");

    public static Instrument Stock(string symbol, string displayName, double tickSize, string currency, string exchange) =>
        new(symbol, displayName, InstrumentKind.Stock, tickSize, PointValue: 1d, currency, exchange);

    public static Instrument Option(
        string symbol,
        string displayName,
        double tickSize,
        double pointValue,
        string currency,
        string exchange,
        string underlying,
        double strike,
        DateOnly expiry,
        OptionRight right)
    {
        if (string.IsNullOrWhiteSpace(underlying))
        {
            throw new ArgumentException("Option underlying is required.", nameof(underlying));
        }

        if (strike <= 0 || !double.IsFinite(strike))
        {
            throw new ArgumentOutOfRangeException(nameof(strike));
        }

        return new(
            symbol,
            displayName,
            InstrumentKind.Options,
            tickSize,
            pointValue,
            currency,
            exchange,
            underlying,
            strike,
            expiry,
            right);
    }

    public double RoundToTick(double price) => PriceMath.RoundToTick(price, TickSize);

    private static string RequireText(string value, string name)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new ArgumentException("Value is required.", name);
        }

        return value.Trim();
    }
}
