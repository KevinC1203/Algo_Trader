using AlgoTrader.Domain.Market;
using AlgoTrader.Domain.Sessions;
using AlgoTrader.Domain.Trading;

namespace AlgoTrader.Application.Abstractions;

public sealed record StrategyParameter(string Name, double Value, double? Min = null, double? Max = null, double? Step = null);

public readonly record struct OrderRequest(OrderTiming Timing, OrderType Type, double? Price)
{
    public static OrderRequest NextBarMarket() => new(OrderTiming.NextBar, OrderType.Market, null);

    public static OrderRequest NextBarStop(double price) => new(OrderTiming.NextBar, OrderType.Stop, price);

    public static OrderRequest NextBarLimit(double price) => new(OrderTiming.NextBar, OrderType.Limit, price);

    public static OrderRequest ThisBarOnClose() => new(OrderTiming.ThisBarOnClose, OrderType.Market, null);
}

/// <summary>
/// Unified strategy port for backtests and live trading.
/// Native C# strategies implement this directly. The Phase 1 PowerLanguage
/// transpiler will emit implementations of this same interface.
/// </summary>
public interface IStrategy
{
    string Name { get; }

    string Description { get; }

    IReadOnlyList<StrategyParameter> Parameters { get; }

    /// <summary>
    /// Largest <c>barsBack</c> index the strategy will read on this stream.
    /// The engine waits until that many bars exist. Data2 can require more history than Data1.
    /// </summary>
    int MaxBarsBack(int dataStream);

    void OnInit(IStrategyContext context);

    void OnBarClose(IStrategyContext context);

    /// <summary>IOG hook. The event engine may also submit orders from here when intrabar generation is on.</summary>
    void OnTick(IStrategyContext context, Tick tick);

    /// <summary>
    /// Unified evaluation hook. The event engine calls this for every
    /// <see cref="StrategyEventKind"/>, including each intrabar tick when IOG is on.
    /// </summary>
    void OnEvaluate(IStrategyContext context, StrategyEventKind kind);
}

public enum StrategyEventKind
{
    BarClose,
    Tick,
    Timer,
    Fill,
}

public interface IStrategyContext
{
    /// <summary>Zero-based index into Data1.</summary>
    int CurrentBarIndex { get; }

    /// <summary>One-based MultiCharts <c>currentbar</c> on Data1.</summary>
    int CurrentBar { get; }

    DateTimeOffset Time { get; }

    DateOnly TradingDate { get; }

    TimeOnly ClockTime { get; }

    int DataStreamCount { get; }

    Instrument Instrument { get; }

    int MaxEntriesPerDirection { get; }

    PositionSide MarketPosition { get; }

    int CurrentContracts { get; }

    double EntryPrice { get; }

    IReadOnlyList<Bar> Bars(int dataStream = 1);

    Bar Bar(int dataStream = 1, int barsBack = 0);

    double Open(int dataStream = 1, int barsBack = 0);

    double High(int dataStream = 1, int barsBack = 0);

    double Low(int dataStream = 1, int barsBack = 0);

    double Close(int dataStream = 1, int barsBack = 0);

    double Volume(int dataStream = 1, int barsBack = 0);

    /// <summary>Calendar-day high. <paramref name="daysBack"/> 0 is the current day so far; 1 is the previous calendar day.</summary>
    double HighD(int daysBack);

    double LowD(int daysBack);

    double CloseD(int daysBack);

    /// <summary>Unrealized profit of the open position, in currency. Zero when flat.</summary>
    double OpenPositionProfit { get; }

    /// <summary>Closed-trade profit. <paramref name="tradesAgo"/> 1 is the most recent exit.</summary>
    double PositionProfit(int tradesAgo);

    /// <summary>Exits already filled on the current bar's calendar day, including earlier fills on this bar.</summary>
    int ExitsToday();

    bool InSession(SessionPhase phase);

    void Buy(string signalName, int contracts, OrderRequest request);

    void Sell(string signalName, int contracts, OrderRequest request);

    void SellShort(string signalName, int contracts, OrderRequest request);

    void BuyToCover(string signalName, int contracts, OrderRequest request);

    /// <summary>Active only on the bar where it is called. Currency amount, as in MultiCharts.</summary>
    void SetStopLoss(double amountCurrency);

    /// <summary>Active only on the bar where it is called. Currency amount, as in MultiCharts.</summary>
    void SetProfitTarget(double amountCurrency);
}

public abstract class StrategyBase : IStrategy
{
    public abstract string Name { get; }

    public virtual string Description => string.Empty;

    public virtual IReadOnlyList<StrategyParameter> Parameters => [];

    public virtual int MaxBarsBack(int dataStream) => 0;

    public virtual void OnInit(IStrategyContext context)
    {
    }

    public abstract void OnBarClose(IStrategyContext context);

    public virtual void OnTick(IStrategyContext context, Tick tick)
    {
    }

    public virtual void OnEvaluate(IStrategyContext context, StrategyEventKind kind)
    {
    }
}
