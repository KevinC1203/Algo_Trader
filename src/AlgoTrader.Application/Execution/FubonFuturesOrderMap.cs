using AlgoTrader.Domain.Trading;

namespace AlgoTrader.Application.Execution;

/// <summary>
/// Futures order fields for Fubon Neo 2.5.0 <c>FutOpt.PlaceOrder</c> / <c>CancelOrder</c>.
/// Names match the C# library: Buy/Sell, Limit/Market, Rod/Ioc/Fok, Future/FutureNight, Auto.
/// </summary>
public sealed record FubonFuturesOrderSpec(
    string Account,
    string Symbol,
    string BuySell,
    string PriceType,
    string Price,
    int Lot,
    string TimeInForce,
    string MarketType,
    string OrderType,
    string UserDef);

public static class FubonFuturesOrderMap
{
    public static bool TryPlace(BrokerOrderRequest request, string account, out FubonFuturesOrderSpec spec, out string error)
    {
        spec = null!;
        if (string.IsNullOrWhiteSpace(account))
        {
            error = "A futures account is required.";
            return false;
        }

        if (string.IsNullOrWhiteSpace(request.Symbol))
        {
            error = "Symbol is required.";
            return false;
        }

        if (request.Quantity < 1)
        {
            error = "Quantity must be at least 1.";
            return false;
        }

        if (request.Type is OrderType.Stop or OrderType.StopLimit)
        {
            error = "Fubon FutOptPriceType has Limit, Market, RangeMarket, and Reference. Stop orders are not sent.";
            return false;
        }

        var priceType = request.Type == OrderType.Market ? "Market" : "Limit";
        var price = request.Type == OrderType.Limit
            ? (request.LimitPrice?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "")
            : "";
        if (request.Type == OrderType.Limit && string.IsNullOrWhiteSpace(price))
        {
            error = "A limit price is required.";
            return false;
        }

        spec = new FubonFuturesOrderSpec(
            account.Trim(),
            request.Symbol.Trim(),
            request.Action is OrderAction.Buy or OrderAction.BuyToCover ? "Buy" : "Sell",
            priceType,
            price,
            request.Quantity,
            request.TimeInForce switch
            {
                TimeInForce.Rod => "Rod",
                TimeInForce.Ioc => "Ioc",
                TimeInForce.Fok => "Fok",
                _ => "Rod",
            },
            request.Session == BrokerSession.Night ? "FutureNight" : "Future",
            "Auto",
            UserDef(request.ClientOrderId));
        error = "";
        return true;
    }

    public static string UserDef(string clientOrderId)
    {
        var chars = clientOrderId.Where(char.IsLetterOrDigit).Take(10).ToArray();
        return chars.Length == 0 ? "AT" : new string(chars);
    }
}
