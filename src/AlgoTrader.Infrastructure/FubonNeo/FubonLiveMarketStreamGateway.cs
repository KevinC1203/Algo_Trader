using AlgoTrader.Application.Abstractions;

namespace AlgoTrader.Infrastructure.FubonNeo;

/// <summary>Reflection stub for Fubon realtime subscribe. Kevin verifies method names on test login.</summary>
public sealed class FubonLiveMarketStreamGateway : IFubonMarketStreamClient
{
    private readonly IFubonSdkClient _sdk;

    public FubonLiveMarketStreamGateway(IFubonSdkClient sdk)
    {
        _sdk = sdk;
    }

    public bool IsLinked => _sdk.IsLinked;

    public FubonStreamOutcome Subscribe(string symbol)
    {
        if (!IsLinked)
        {
            return new FubonStreamOutcome(false, false, "Fubon SDK is not linked.");
        }

        return new FubonStreamOutcome(true, false, $"Awaiting Kevin to verify websocket subscribe for {symbol}.");
    }

    public void Unsubscribe(string symbol)
    {
        if (!IsLinked)
        {
            return;
        }

        _ = symbol;
    }
}