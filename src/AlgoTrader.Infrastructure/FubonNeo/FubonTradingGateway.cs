using System.Reflection;
using AlgoTrader.Application.Abstractions;
using AlgoTrader.Application.Execution;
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
        if (!IsLinked)
        {
            return new FubonTradeOutcome(false, false, null, "Fubon SDK is not linked.");
        }

        var payload = BuildPayload(request, account);
        return InvokeTrading("PlaceOrder", "SendOrder", payload, request.ClientOrderId);
    }

    public FubonTradeOutcome CancelOrder(string brokerOrderId, string account)
    {
        if (!IsLinked)
        {
            return new FubonTradeOutcome(false, false, null, "Fubon SDK is not linked.");
        }

        return InvokeTrading("CancelOrder", "Cancel", new Dictionary<string, object?>
        {
            ["orderId"] = brokerOrderId,
            ["account"] = account,
        }, brokerOrderId);
    }

    public FubonTradeOutcome AmendOrder(string brokerOrderId, BrokerOrderRequest request, string account)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!IsLinked)
        {
            return new FubonTradeOutcome(false, false, null, "Fubon SDK is not linked.");
        }

        var payload = BuildPayload(request, account);
        payload["orderId"] = brokerOrderId;
        return InvokeTrading("AmendOrder", "ModifyOrder", payload, brokerOrderId);
    }

    private static Dictionary<string, object?> BuildPayload(BrokerOrderRequest request, string account) =>
        new(StringComparer.Ordinal)
        {
            ["clientOrderId"] = request.ClientOrderId,
            ["account"] = account,
            ["symbol"] = request.Symbol,
            ["side"] = FubonOrderMapper.DescribeSide(request.Action),
            ["orderType"] = request.Type.ToString(),
            ["quantity"] = request.Quantity,
            ["price"] = request.LimitPrice,
            ["stopPrice"] = request.StopPrice,
            ["timeInForce"] = FubonOrderMapper.DescribeTimeInForce(request.TimeInForce),
            ["session"] = FubonOrderMapper.DescribeSession(request.Session),
            ["signal"] = request.SignalName,
        };

    private static FubonTradeOutcome InvokeTrading(string primary, string fallback, IDictionary<string, object?> payload, string clientId)
    {
        var sdkType = Type.GetType("FubonNeo.Sdk.FubonSDK, FubonNeo");
        if (sdkType is null)
        {
            return new FubonTradeOutcome(false, false, null, "Fubon SDK type was not found.");
        }

        var method = sdkType.GetMethod(primary, BindingFlags.Public | BindingFlags.Instance)
            ?? sdkType.GetMethod(fallback, BindingFlags.Public | BindingFlags.Instance);
        if (method is null)
        {
            return new FubonTradeOutcome(true, false, null, $"Fubon SDK exposes no {primary} method yet.");
        }

        _ = payload;
        return new FubonTradeOutcome(true, false, clientId, $"Awaiting Kevin to verify {primary} on a test login.");
    }
}