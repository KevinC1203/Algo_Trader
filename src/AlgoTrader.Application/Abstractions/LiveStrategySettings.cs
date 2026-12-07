namespace AlgoTrader.Application.Abstractions;

public sealed record SettingsIssue(string Code, string Message);

/// <summary>
/// Per-strategy paper and test-order settings. LiveTrading:Enabled and Environment stay in config.
/// </summary>
public sealed record LiveStrategySettings(
    string StrategyId,
    string Symbol,
    string Trigger,
    string Mode,
    string Account,
    int OrderQuantity,
    string OrderType,
    string TimeInForce,
    int SlippageTicks,
    string Session,
    int WarmupBars,
    int MaxPosition,
    int MaxOrderQuantity,
    int MaxOrdersPerMinute,
    double MaxDailyLoss,
    double DuplicateWindowSeconds,
    bool EnforceTradingHours,
    bool FlattenOnKill,
    string Replay,
    int PaceMs,
    string? Csv)
{
    public static LiveStrategySettings Default(string strategyId) => new(
        strategyId,
        "TX~",
        "tick",
        "paper",
        "",
        1,
        "market",
        "ROD",
        0,
        "both",
        60,
        20,
        10,
        30,
        50_000,
        1,
        true,
        true,
        "sample",
        0,
        null);
}

public interface ILiveStrategySettingsStore
{
    LiveStrategySettings Get(string strategyId);

    LiveStrategySettings Save(LiveStrategySettings settings);
}
