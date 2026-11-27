using AlgoTrader.Domain.Pricing;

namespace AlgoTrader.Domain.Market;

public sealed record Tick
{
    public Tick(
        DateTimeOffset timestamp,
        string symbol,
        double price,
        double size,
        double? bid = null,
        double? ask = null,
        long? serial = null)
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
        if (serial is < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(serial));
        }

        Bid = bid;
        Ask = ask;
        Serial = serial;
    }

    public DateTimeOffset Timestamp { get; init; }
    public string Symbol { get; init; }
    public double Price { get; init; }
    public double Size { get; init; }
    public double? Bid { get; init; }
    public double? Ask { get; init; }

    /// <summary>Broker print sequence. Gap fill uses it to drop duplicate intraday trades.</summary>
    public long? Serial { get; init; }
}
