using AlgoTrader.Application.Abstractions;

namespace AlgoTrader.Application.Market;

public sealed record FubonSmokeReport(
    bool CredentialsPresent,
    bool Authenticated,
    string Detail,
    string MarketState,
    int OneMinuteBars,
    bool LiveStreamReady,
    bool SdkLinked,
    string? SdkDetail);

/// <summary>
/// Phase 0 market-data smoke: login through the session port, then count local 1-minute bars.
/// Live authentication is reported, not performed, until the SDK is linked.
/// </summary>
public sealed class FubonConnectivitySmoke
{
    private readonly IFubonSession _session;
    private readonly IMarketDataProvider _market;
    private readonly ILiveMarketStream _stream;
    private readonly IFubonSdkClient _sdk;

    public FubonConnectivitySmoke(IFubonSession session, IMarketDataProvider market, ILiveMarketStream stream, IFubonSdkClient sdk)
    {
        _session = session;
        _market = market;
        _stream = stream;
        _sdk = sdk;
    }

    public async Task<FubonSmokeReport> RunAsync(string symbol = "TX~", CancellationToken cancellationToken = default)
    {
        var status = _session.Status;
        var health = await _market.GetHealthAsync(cancellationToken).ConfigureAwait(false);
        var bars = await _market
            .GetHistoricalBarsAsync(new HistoricalBarsRequest(new BarSeriesKey(symbol, "1 min"), null, null), cancellationToken)
            .ConfigureAwait(false);
        return new FubonSmokeReport(
            false,
            status.State == FubonLinkState.Connected,
            status.Message ?? "Fubon session is logged out. Local charts stay available.",
            health.State.ToString(),
            bars.Count,
            !_stream.Status.Running,
            _sdk.IsLinked,
            _sdk.LinkDetail);
    }
}
