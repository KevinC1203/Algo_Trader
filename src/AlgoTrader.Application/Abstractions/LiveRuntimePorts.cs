using AlgoTrader.Domain.Market;

namespace AlgoTrader.Application.Abstractions;

public enum LiveMarketEventKind
{
    Status,
    Tick,
    QuoteBook,
    BarClose,
}

public sealed record LiveMarketEvent(
    LiveMarketEventKind Kind,
    string Symbol,
    DateTimeOffset Time,
    Tick? Tick,
    QuoteBookSnapshot? QuoteBook,
    Bar? Bar,
    string? Detail);

public sealed record LiveStreamRequest(string Symbol, bool ReplaySampleTicks);

public sealed record LiveStreamStatus(
    bool Running,
    string? Symbol,
    string Source,
    int TicksEmitted,
    int BarsEmitted,
    DateTimeOffset? LastEventTime,
    string? Detail);

public interface ILiveMarketStream
{
    LiveStreamStatus Status { get; }

    event Action<LiveMarketEvent>? EventReceived;

    Task<LiveStreamStatus> StartAsync(LiveStreamRequest request, CancellationToken cancellationToken = default);

    Task<LiveStreamStatus> StopAsync(CancellationToken cancellationToken = default);
}

public sealed record LiveRunnerStartRequest(
    string StrategyId,
    string Symbol,
    bool IntrabarOrderGeneration,
    IReadOnlyDictionary<string, double>? Inputs);

public sealed record LiveRunnerSnapshot(
    bool Running,
    string? StrategyId,
    string? Symbol,
    int BarsEvaluated,
    int TicksEvaluated,
    DateTimeOffset? LastBarTime,
    string? Detail);

public interface ILiveStrategyRunner
{
    LiveRunnerSnapshot Snapshot { get; }

    Task<LiveRunnerSnapshot> StartAsync(LiveRunnerStartRequest request, CancellationToken cancellationToken = default);

    Task<LiveRunnerSnapshot> StopAsync(CancellationToken cancellationToken = default);
}

/// <summary>Reflection port for Fubon websocket trades and five-level books.</summary>
public interface IFubonMarketStreamClient
{
    bool IsLinked { get; }

    FubonStreamOutcome Subscribe(string symbol);

    void Unsubscribe(string symbol);
}

public sealed record FubonStreamOutcome(bool Linked, bool Success, string? Message);