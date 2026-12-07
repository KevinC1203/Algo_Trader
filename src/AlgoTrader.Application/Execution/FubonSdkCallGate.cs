namespace AlgoTrader.Application.Execution;

/// <summary>
/// Real Fubon SDK calls are allowed only for the official test socket, and only when live trading is explicitly enabled for Test.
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

        if (!string.Equals(_live.Environment, "Test", StringComparison.OrdinalIgnoreCase))
        {
            reason = "Only the Fubon test environment is enabled. Set LiveTrading:Environment to Test.";
            return false;
        }

        if (string.IsNullOrWhiteSpace(_testWebSocketUrl))
        {
            reason = "Set FubonNeo:TestWebSocketUrl to wss://neoapitest.fbs.com.tw/TASP/XCPXWS before any SDK call.";
            return false;
        }

        if (!IsOfficialTestSocket(_testWebSocketUrl))
        {
            reason = "FubonNeo:TestWebSocketUrl must be the Fubon test socket wss://neoapitest.fbs.com.tw/TASP/XCPXWS. Production is not called.";
            return false;
        }

        reason = "Fubon test SDK calls are allowed.";
        return true;
    }

    public static bool IsOfficialTestSocket(string url)
    {
        var trimmed = url.Trim().TrimEnd('/');
        return string.Equals(trimmed, OfficialTestWebSocketUrl, StringComparison.OrdinalIgnoreCase);
    }
}
