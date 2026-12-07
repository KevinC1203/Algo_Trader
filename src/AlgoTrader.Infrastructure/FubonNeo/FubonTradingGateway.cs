using AlgoTrader.Application.Abstractions;
using AlgoTrader.Domain.Trading;

namespace AlgoTrader.Infrastructure.FubonNeo;

/// <summary>
/// Reflection-only trading surface. When the SDK is not linked, returns structured failures.
/// </summary>
public sealed class FubonTradingGateway : IFubonTradingClient
{
    private readonly IFubonSdkClient _sessionSdk;

    public FubonTradingGateway(IFubonSdkClient sessionSdk)
    {
        _sessionSdk = sessionSdk;
    }

    public bool IsLinked => _sessionSdk.IsLinked;

    public FubonTradeOutcome PlaceOrder(BrokerOrderRequest request, string account)
    {
        ArgumentNullException.ThrowIfNull(request);
        return _sessionSdk.PlaceFuturesOrder(request, account);
    }

    public FubonTradeOutcome CancelOrder(string brokerOrderId, string account)
    {
        return _sessionSdk.CancelFuturesOrder(brokerOrderId, account);
    }

    public FubonTradeOutcome AmendOrder(string brokerOrderId, BrokerOrderRequest request, string account)
    {
        ArgumentNullException.ThrowIfNull(request);
        _ = brokerOrderId;
        _ = account;
        return new FubonTradeOutcome(false, false, null, "Fubon amend is not sent. PlaceOrder and CancelOrder are the wired futures methods.");
    }
}