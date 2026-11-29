namespace AlgoTrader.Domain.Market;

/// <summary>One side of the Fubon five-level book.</summary>
public sealed record QuoteBookLevel(double Price, double Size);

/// <summary>Five bid and five ask levels as delivered by the Neo websocket.</summary>
public sealed record QuoteBookSnapshot(
    string Symbol,
    DateTimeOffset Time,
    IReadOnlyList<QuoteBookLevel> Bids,
    IReadOnlyList<QuoteBookLevel> Asks)
{
    public double? BestBid => Bids.Count > 0 ? Bids[0].Price : null;

    public double? BestAsk => Asks.Count > 0 ? Asks[0].Price : null;
}