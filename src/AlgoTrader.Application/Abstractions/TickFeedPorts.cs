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

public sealed record MarketFeedRequest(string Symbol, bool Replay, IReadOnlyList<Tick>? Script = null);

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
    IReadOnlyList<Bar>? WarmupBars);

public sealed record TickLiveSnapshot(
    bool Running,
    string Mode,
    string Trigger,
    string Symbol,
    int TicksSeen,
    int OrdersSent,
    int OrdersRejected,
    bool Killed,
    string FeedHealth,
    string Detail,
    Position Theoretical,
    Position Broker,
    string Reconciliation);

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

    IReadOnlyList<AuditEntry> Recent(int take = 50);
}
