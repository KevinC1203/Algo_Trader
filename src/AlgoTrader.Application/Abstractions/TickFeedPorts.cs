using AlgoTrader.Domain.Market;
using AlgoTrader.Domain.Trading;

namespace AlgoTrader.Application.Abstractions;

public enum MarketFeedHealth
{
    Idle,
    Live,
    Replay,
    Stale,
    Gap,
    Disconnected,
}

public sealed record MarketFeedStatus(
    bool Running,
    string Symbol,
    MarketFeedHealth Health,
    int Ticks,
    DateTimeOffset? LastTickTime,
    string Detail);

public sealed record MarketFeedRequest(string Symbol, bool Replay, IReadOnlyList<Tick>? Script = null, int PaceMs = 0);

/// <summary>Realtime or replayed trade prints. Live mode never places orders.</summary>
public interface IMarketDataFeed
{
    MarketFeedStatus Status { get; }

    event Action<Tick>? TickReceived;

    Task<MarketFeedStatus> StartAsync(MarketFeedRequest request, CancellationToken cancellationToken = default);

    Task<MarketFeedStatus> StopAsync(CancellationToken cancellationToken = default);
}

public enum TickRunMode
{
    Paper,
    Live,
}

public enum TickTrigger
{
    Tick,
    BarClose,
}

public sealed record TickLiveStart(
    string StrategyId,
    string Symbol,
    TickRunMode Mode,
    TickTrigger Trigger,
    bool ConfirmLive,
    string? PineSource,
    IReadOnlyList<Bar>? WarmupBars,
    IReadOnlyList<Tick>? ReplayTicks = null,
    int PaceMs = 0,
    bool FlattenOnKill = true,
    int OrderQuantity = 0,
    string? OrderType = null,
    string? TimeInForce = null,
    int SlippageTicks = 0,
    string? Session = null,
    bool? EnforceTradingHours = null,
    double DuplicateWindowSeconds = 1,
    int MaxOrderQuantity = 0,
    int MaxPosition = 0,
    int MaxOrdersPerMinute = 0,
    double MaxDailyLoss = 0,
    string? Account = null,
    string? StudySource = null);

public sealed record TickOrderRow(int Id, string Signal, string Action, string Type, int Quantity, double? Price);

public sealed record TickFillRow(string Signal, string Action, double Price, int Quantity, DateTimeOffset Time);

public sealed record TickLiveSnapshot(
    bool Running,
    string Mode,
    string Trigger,
    string Symbol,
    int TicksSeen,
    int OutOfHoursTicks,
    int OrdersSent,
    int OrdersRejected,
    bool Killed,
    string FeedHealth,
    string Detail,
    Position Theoretical,
    Position Broker,
    string Reconciliation,
    string StrategyId,
    double RealizedPnl,
    IReadOnlyList<TickOrderRow> Working,
    IReadOnlyList<TickFillRow> Fills);

public interface ITickLiveRunner
{
    TickLiveSnapshot Snapshot { get; }

    Task<TickLiveSnapshot> StartAsync(TickLiveStart request, CancellationToken cancellationToken = default);

    Task<TickLiveSnapshot> StopAsync(CancellationToken cancellationToken = default);

    Task<TickLiveSnapshot> KillAsync(CancellationToken cancellationToken = default);
}

public sealed record AuditEntry(DateTimeOffset Time, string Kind, string Detail);

public interface ILiveAuditLog
{
    void Append(string kind, string detail);

    IReadOnlyList<AuditEntry> Recent(int take = 200);
}
