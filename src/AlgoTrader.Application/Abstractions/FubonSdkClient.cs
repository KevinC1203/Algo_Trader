using AlgoTrader.Domain.Market;
using AlgoTrader.Domain.Trading;

namespace AlgoTrader.Application.Abstractions;

public sealed record FubonSdkLoginOutcome(bool Linked, bool Success, string? Message, IReadOnlyList<FubonTradingAccount> Accounts);

public sealed record FubonMarketSubscribeOutcome(bool Accepted, string Detail);

/// <summary>Order or fill notice raised by the SDK callback. No SDK types cross this boundary.</summary>
public sealed record FubonBrokerNotice(
    string Kind,
    string Code,
    string? OrderNo,
    string? Symbol,
    int? Status,
    int? FilledLot,
    string? Detail);

/// <summary>Login, futures orders, and the futures trade websocket. Implementations stay in Infrastructure/FubonNeo.</summary>
public interface IFubonSdkClient
{
    bool IsLinked { get; }

    string? LinkDetail { get; }

    FubonSdkLoginOutcome Login(FubonLoginCredentials credentials);

    void Logout();

    FubonTradeOutcome PlaceFuturesOrder(BrokerOrderRequest request, string account);

    FubonTradeOutcome CancelFuturesOrder(string brokerOrderId, string account);

    FubonMarketSubscribeOutcome SubscribeFutureTrades(string symbol, bool afterHours);

    event Action<Tick>? TradeReceived;

    event Action<FubonBrokerNotice>? BrokerNoticeReceived;
}