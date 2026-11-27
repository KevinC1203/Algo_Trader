using AlgoTrader.Domain.Pricing;

namespace AlgoTrader.Domain.Market;

public sealed record Tick
{
    public Tick(DateTimeOffset timestamp, string symbol, double price, double size, double? bid = null, double? ask = null)
    {
        if (string.IsNullOrWhiteSpace(symbol))
        {
            throw new ArgumentException("Symbol is required.", nameof(symbol));
        }

        PriceMath.RequireFinite(price, nameof(price));
        PriceMath.RequireFinite(size, nameof(size));
        if (size < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(size));
        }

        Timestamp = timestamp;
        Symbol = symbol.Trim();
        Price = price;
        Size = size;
        Bid = bid;
        Ask = ask;
    }

    public DateTimeOffset Timestamp { get; init; }
    public string Symbol { get; init; }
    public double Price { get; init; }
    public double Size { get; init; }
    public double? Bid { get; init; }
    public double? Ask { get; init; }
}
