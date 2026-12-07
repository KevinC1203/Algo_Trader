namespace AlgoTrader.Application.Execution;

/// <summary>
/// Real Fubon SDK calls are allowed when live trading is enabled for Test (official test socket) or Production (SDK default endpoint).
/// </summary>
public sealed class FubonSdkCallGate
{
    public const string OfficialTestWebSocketUrl = "wss://neoapitest.fbs.com.tw/TASP/XCPXWS";

    private readonly LiveTradingOptions _live;
    private readonly string? _testWebSocketUrl;

    public FubonSdkCallGate(LiveTradingOptions live, string? testWebSocketUrl)
    {
        _live = live;
        _testWebSocketUrl = testWebSocketUrl;
    }

    public bool Allow(out string reason)
    {
        if (!_live.Enabled)
        {
            reason = "LiveTrading:Enabled is false.";
            return false;
        }

        if (!LiveTradingEnvironments.TryParse(_live.Environment, out var environment))
        {
            reason =
                $"LiveTrading:Environment must be {LiveTradingEnvironments.Test} or {LiveTradingEnvironments.Production}. Current value is '{_live.Environment}'.";
            return false;
        }

        if (LiveTradingEnvironments.IsProduction(environment))
        {
            reason = "Fubon production SDK calls are allowed (official SDK default endpoint).";
            return true;
        }

        if (string.IsNullOrWhiteSpace(_testWebSocketUrl))
        {
            reason =
                $"Fubon test environment requires FubonNeo:TestWebSocketUrl to be {OfficialTestWebSocketUrl} before any SDK call.";
            return false;
        }

        if (!IsOfficialTestSocket(_testWebSocketUrl))
        {
            reason =
                $"FubonNeo:TestWebSocketUrl must be the Fubon test socket {OfficialTestWebSocketUrl} when LiveTrading:Environment is {LiveTradingEnvironments.Test}.";
            return false;
        }

        reason = $"Fubon test SDK calls are allowed ({OfficialTestWebSocketUrl}).";
        return true;
    }

    public static bool IsOfficialTestSocket(string url)
    {
        var trimmed = url.Trim().TrimEnd('/');
        return string.Equals(trimmed, OfficialTestWebSocketUrl, StringComparison.OrdinalIgnoreCase);
    }
}