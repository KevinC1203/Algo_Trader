namespace AlgoTrader.Application.Execution;

/// <summary>
/// Live broker orders stay off until config, the test environment, and an explicit confirmation all agree.
/// </summary>
public sealed class LiveTradingOptions
{
    public const string SectionName = "LiveTrading";

    public bool Enabled { get; init; }

    /// <summary>Test or Live. Production orders require Live plus confirmation. The default is Test.</summary>
    public string Environment { get; init; } = "Test";

    public bool EnforceTradingHours { get; init; } = true;

    public int StaleTickSeconds { get; init; } = 30;

    public string Account { get; init; } = "";

    /// <summary>Paper kill flattens by default. Live flatten still goes through the risk guard.</summary>
    public bool FlattenOnKill { get; init; } = true;

    public int AuditCapacity { get; init; } = 2000;

    /// <summary>Empty uses data/live-audit.log under the application base directory.</summary>
    public string AuditPath { get; init; } = "";

    /// <summary>Empty uses data/live-settings under the application base directory.</summary>
    public string SettingsPath { get; init; } = "";
}

public sealed class LiveTradingGate
{
    private readonly LiveTradingOptions _options;
    private bool _killed;

    public LiveTradingGate(LiveTradingOptions options)
    {
        _options = options;
    }

    public bool Killed => _killed;

    public void Kill() => _killed = true;

    public void ResetKill() => _killed = false;

    public bool AllowBrokerOrders(bool confirmLive, out string reason)
    {
        if (_killed)
        {
            reason = "Kill switch is on.";
            return false;
        }

        if (!_options.Enabled)
        {
            reason = "LiveTrading:Enabled is false.";
            return false;
        }

        if (!confirmLive)
        {
            reason = "Live orders need an explicit confirmation.";
            return false;
        }

        if (!string.Equals(_options.Environment, "Test", StringComparison.OrdinalIgnoreCase))
        {
            reason = "Only the Fubon test environment is enabled. Set LiveTrading:Environment to Test.";
            return false;
        }

        reason = "Test-environment live orders are allowed.";
        return true;
    }

    public static bool InTaiwanFuturesHours(DateTimeOffset time)
    {
        var local = time.ToOffset(TimeSpan.FromHours(8));
        var clock = TimeOnly.FromTimeSpan(local.TimeOfDay);
        var day = clock >= new TimeOnly(8, 45) && clock <= new TimeOnly(13, 45);
        var night = clock >= new TimeOnly(15, 0) || clock < new TimeOnly(5, 0);
        return day || night;
    }
}
