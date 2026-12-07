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
        var outcome = _sdk.SubscribeFutureTrades(symbol, afterHours: false);
        return new FubonStreamOutcome(IsLinked || outcome.Accepted, outcome.Accepted, outcome.Detail);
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