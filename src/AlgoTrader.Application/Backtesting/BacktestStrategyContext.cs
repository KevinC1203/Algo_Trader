using AlgoTrader.Application.Abstractions;
using AlgoTrader.Application.Market;
using AlgoTrader.Domain.Backtest;
using AlgoTrader.Domain.Market;
using AlgoTrader.Domain.Sessions;
using AlgoTrader.Domain.Trading;

namespace AlgoTrader.Application.Backtesting;

public enum StrategyPhase
{
    Init,
    Tick,
    BarClose,
}

public sealed class PendingStrategyOrder
{
    public required string Id { get; init; }

    public required string SignalName { get; init; }

    public required OrderAction Action { get; init; }

    public required int Quantity { get; init; }

    public required OrderTiming Timing { get; init; }

    public required OrderType Type { get; init; }

    public double? TriggerPrice { get; init; }
}

/// <summary>
/// Backtest view of <see cref="IStrategyContext"/>. Orders are buffered for the
/// engine so "this bar on close" can be applied before next-bar market orders
/// regardless of the order the strategy called them.
/// </summary>
public sealed class BacktestStrategyContext : IStrategyContext
{
    private readonly MultiDataSeries _data;
    private readonly BacktestConfig _config;
    private readonly CalendarDayCalculator _days;
    private readonly List<Order> _orders;
    private AlignedBar? _aligned;
    private int _nextOrderNumber = 1;

    public BacktestStrategyContext(
        MultiDataSeries data,
        BacktestConfig config,
        CalendarDayCalculator days,
        List<Order> orders)
    {
        _data = data;
        _config = config;
        _days = days;
        _orders = orders;
        Instrument = data.Primary.Instrument;
    }

    public StrategyPhase Phase { get; set; } = StrategyPhase.Init;

    public int CurrentBarIndex { get; private set; } = -1;

    public int CurrentBar => CurrentBarIndex + 1;

    public DateTimeOffset Time { get; private set; }

    public DateOnly TradingDate => DateOnly.FromDateTime(Time.DateTime);

    public TimeOnly ClockTime => TimeOnly.FromTimeSpan(Time.TimeOfDay);

    public int DataStreamCount => _data.Streams.Count;

    public Instrument Instrument { get; }

    public int MaxEntriesPerDirection => _config.MaxEntriesPerDirection;

    public PositionSide MarketPosition { get; set; } = PositionSide.Flat;

    public int CurrentContracts { get; set; }

    public double EntryPrice { get; set; }

    public List<PendingStrategyOrder> Pending { get; } = [];

    public double? StopLossCurrency { get; private set; }

    public double? ProfitTargetCurrency { get; private set; }

    public IReadOnlyList<Bar> Bars(int dataStream = 1)
    {
        var count = Snapshot(dataStream).ClosedCount;
        return _data.Require(dataStream).Bars.Take(count).ToArray();
    }

    public Bar Bar(int dataStream = 1, int barsBack = 0)
    {
        if (barsBack < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(barsBack));
        }

        var snapshot = Snapshot(dataStream);
        if (barsBack >= snapshot.ClosedCount)
        {
            throw new InvalidOperationException(
                $"Data{dataStream}[{barsBack}] is not available yet ({snapshot.ClosedCount} closed bars).");
        }

        return _data.Require(dataStream).Bars[snapshot.ClosedCount - 1 - barsBack];
    }

    public double Open(int dataStream = 1, int barsBack = 0) => Bar(dataStream, barsBack).Open;

    public double High(int dataStream = 1, int barsBack = 0) => Bar(dataStream, barsBack).High;

    public double Low(int dataStream = 1, int barsBack = 0) => Bar(dataStream, barsBack).Low;

    public double Close(int dataStream = 1, int barsBack = 0) => Bar(dataStream, barsBack).Close;

    public double Volume(int dataStream = 1, int barsBack = 0) => Bar(dataStream, barsBack).Volume;

    public double HighD(int daysBack) => _days.HighD(CurrentBarIndex, daysBack);

    public double LowD(int daysBack) => _days.LowD(CurrentBarIndex, daysBack);

    public double CloseD(int daysBack) => _days.CloseD(CurrentBarIndex, daysBack);

    public double OpenPositionProfit { get; set; }

    public IReadOnlyList<double> ClosedProfits { get; set; } = [];

    public int TodayExits { get; set; }

    public double PositionProfit(int tradesAgo)
    {
        if (tradesAgo <= 0 || tradesAgo > ClosedProfits.Count)
        {
            return 0;
        }

        return ClosedProfits[^tradesAgo];
    }

    public int ExitsToday() => TodayExits;

    public bool InSession(SessionPhase phase) => _config.Session.IsIn(phase, ClockTime);

    public void Buy(string signalName, int contracts, OrderRequest request) =>
        Queue(OrderAction.Buy, signalName, contracts, request);

    public void Sell(string signalName, int contracts, OrderRequest request) =>
        Queue(OrderAction.Sell, signalName, contracts, request);

    public void SellShort(string signalName, int contracts, OrderRequest request) =>
        Queue(OrderAction.SellShort, signalName, contracts, request);

    public void BuyToCover(string signalName, int contracts, OrderRequest request) =>
        Queue(OrderAction.BuyToCover, signalName, contracts, request);

    public void SetStopLoss(double amountCurrency)
    {
        EnsureBarCloseOrder();
        if (amountCurrency < 0 || !double.IsFinite(amountCurrency))
        {
            throw new ArgumentOutOfRangeException(nameof(amountCurrency));
        }

        StopLossCurrency = amountCurrency;
    }

    public void SetProfitTarget(double amountCurrency)
    {
        EnsureBarCloseOrder();
        if (amountCurrency < 0 || !double.IsFinite(amountCurrency))
        {
            throw new ArgumentOutOfRangeException(nameof(amountCurrency));
        }

        ProfitTargetCurrency = amountCurrency;
    }

    public void BeginBar(AlignedBar aligned)
    {
        _aligned = aligned;
        CurrentBarIndex = aligned.PrimaryIndex;
        Time = aligned.Primary.Timestamp;
        Pending.Clear();
        StopLossCurrency = null;
        ProfitTargetCurrency = null;
    }

    private DataStreamSnapshot Snapshot(int dataStream)
    {
        if (_aligned is null)
        {
            throw new InvalidOperationException("Strategy context is not positioned on a bar.");
        }

        if (!_aligned.Streams.TryGetValue(dataStream, out var snapshot))
        {
            throw new KeyNotFoundException($"Data{dataStream} is not loaded.");
        }

        return snapshot;
    }

    private void Queue(OrderAction action, string signalName, int contracts, OrderRequest request)
    {
        EnsureBarCloseOrder();
        if (string.IsNullOrWhiteSpace(signalName))
        {
            throw new ArgumentException("Signal name is required.", nameof(signalName));
        }

        if (contracts <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(contracts));
        }

        if (request.Type is OrderType.Stop or OrderType.Limit && request.Price is null)
        {
            throw new ArgumentException("Stop and limit orders require a trigger price.");
        }

        if (request.Type == OrderType.StopLimit)
        {
            throw new NotSupportedException("Stop-limit orders are not filled in the Phase 0 engine.");
        }

        double? trigger = request.Price is null ? null : Instrument.RoundToTick(request.Price.Value);
        var id = _nextOrderNumber.ToString();
        _nextOrderNumber++;
        var order = new Order(
            id,
            signalName.Trim(),
            action,
            request.Type,
            request.Timing,
            contracts,
            trigger,
            CurrentBarIndex,
            Time);
        _orders.Add(order);
        Pending.Add(new PendingStrategyOrder
        {
            Id = id,
            SignalName = order.SignalName,
            Action = action,
            Quantity = contracts,
            Timing = request.Timing,
            Type = request.Type,
            TriggerPrice = trigger,
        });
    }

    private void EnsureBarCloseOrder()
    {
        if (Phase == StrategyPhase.Tick)
        {
            throw new InvalidOperationException(
                "Intrabar order generation is Phase 1 batch 2. OnTick may update state, and it cannot submit orders in Phase 0.");
        }

        if (Phase != StrategyPhase.BarClose)
        {
            throw new InvalidOperationException("Orders can only be submitted from OnBarClose.");
        }
    }
}
