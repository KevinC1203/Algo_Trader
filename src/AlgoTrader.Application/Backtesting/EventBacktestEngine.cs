using AlgoTrader.Application.Abstractions;
using AlgoTrader.Application.Execution;
using AlgoTrader.Application.Market;
using AlgoTrader.Domain.Backtest;
using AlgoTrader.Domain.Market;
using AlgoTrader.Domain.Sessions;
using AlgoTrader.Domain.Trading;

namespace AlgoTrader.Application.Backtesting;

public sealed record ResearchConfig
{
    public double InitialCapital { get; init; } = 100_000d;

    /// <summary>Default TX futures cost schedule. Pass <see cref="CostSchedule.None"/> for a frictionless run.</summary>
    public CostSchedule Costs { get; init; } = CostSchedule.TaiwanIndexFutures;

    public bool IntrabarOrderGeneration { get; init; }

    public int MaxEntriesPerDirection { get; init; } = 1;

    public TradingSession Session { get; init; } = TradingSession.TaiwanIndexFutures;
}

public sealed record ResearchReport(BacktestReport Report, BacktestPrecision Precision)
{
    public IReadOnlyList<StrategySignal> Markers => Report.Signals;
}

/// <summary>
/// Event replay over historical bars. One instance holds no shared mutable state;
/// parallel optimization constructs one engine per thread.
/// IOG walks real ticks when the series has them, otherwise a one-minute OHLC magnifier.
/// </summary>
public sealed class EventBacktestEngine
{
    private readonly IMultiDataSynchronizer _synchronizer;

    public EventBacktestEngine()
        : this(new MultiDataSynchronizer())
    {
    }

    public EventBacktestEngine(IMultiDataSynchronizer synchronizer)
    {
        _synchronizer = synchronizer;
    }

    public ResearchReport Run(IStrategy strategy, MultiDataSeries data, ResearchConfig config)
    {
        ArgumentNullException.ThrowIfNull(strategy);
        ArgumentNullException.ThrowIfNull(data);
        ArgumentNullException.ThrowIfNull(config);
        var aligned = _synchronizer.Align(data);
        var columns = new BarColumns(data.Primary.Bars);
        if (columns.Count != aligned.Count)
        {
            throw new InvalidOperationException("Bar columns and the aligned series diverged.");
        }

        var days = new CalendarDayCalculator(data.Primary.Bars);
        var venue = new SimulatedExecutionVenue(data.Primary.Instrument, config.Costs, config.MaxEntriesPerDirection);
        var context = new ResearchStrategyContext(data, config, days, config.IntrabarOrderGeneration);
        var precision = config.IntrabarOrderGeneration
            ? data.Ticks.Count > 0 ? BacktestPrecision.Tick : BacktestPrecision.MagnifiedOneMinute
            : BacktestPrecision.BarClose;

        context.Phase = StrategyPhase.Init;
        strategy.OnInit(context);

        for (var i = 0; i < aligned.Count; i++)
        {
            var bar = aligned[i].Primary;
            var ready = IsReady(strategy, data, aligned[i]);
            if (ready)
            {
                Publish(context, venue, aligned[i]);
                context.Phase = StrategyPhase.BarClose;
                context.BeginOrders();
            }

            if (config.IntrabarOrderGeneration)
            {
                WalkPath(strategy, context, venue, data, aligned, i, ready);
            }
            else if (i > 0 || venue.Working.Count > 0)
            {
                var before = venue.Fills.Count;
                venue.ProcessBar(bar, i);
                if (venue.Fills.Count > before && ready)
                {
                    Publish(context, venue, aligned[i]);
                    context.Phase = StrategyPhase.Tick;
                    strategy.OnEvaluate(context, StrategyEventKind.Fill);
                }
            }

            if (!ready)
            {
                continue;
            }

            Publish(context, venue, aligned[i]);
            context.ClosedProfits = venue.Trades.Select(trade => trade.Profit).ToArray();
            context.Phase = StrategyPhase.BarClose;
            strategy.OnEvaluate(context, StrategyEventKind.Timer);
            strategy.OnBarClose(context);
            strategy.OnEvaluate(context, StrategyEventKind.BarClose);
            Settle(venue, context, bar, i);
        }

        return new ResearchReport(BuildReport(strategy.Name, config, venue, aligned, data.Primary.Instrument), precision);
    }

    private static void WalkPath(
        IStrategy strategy,
        ResearchStrategyContext context,
        SimulatedExecutionVenue venue,
        MultiDataSeries data,
        IReadOnlyList<AlignedBar> aligned,
        int index,
        bool ready)
    {
        var bar = aligned[index].Primary;
        var previousClose = index == 0 ? (double?)null : aligned[index - 1].Primary.Close;
        var from = index == 0 ? DateTimeOffset.MinValue : aligned[index - 1].Primary.Timestamp;
        var ticks = data.Ticks.Where(tick => tick.Timestamp > from && tick.Timestamp <= bar.Timestamp).ToArray();
        double? previous = previousClose;
        if (ticks.Length > 0)
        {
            foreach (var tick in ticks)
            {
                Step(strategy, context, venue, aligned[index], index, ready, previous, tick.Price, tick);
                previous = tick.Price;
            }

            return;
        }

        foreach (var price in BarMagnifier.Path(bar))
        {
            Step(strategy, context, venue, aligned[index], index, ready, previous, price, null);
            previous = price;
        }
    }

    private static void Step(
        IStrategy strategy,
        ResearchStrategyContext context,
        SimulatedExecutionVenue venue,
        AlignedBar aligned,
        int index,
        bool ready,
        double? previous,
        double price,
        Tick? tick)
    {
        var before = venue.Fills.Count;
        venue.ProcessPrice(previous, price, aligned.Primary.Timestamp, index);
        if (!ready)
        {
            return;
        }

        Publish(context, venue, aligned);
        context.Phase = StrategyPhase.Tick;
        if (venue.Fills.Count > before)
        {
            strategy.OnEvaluate(context, StrategyEventKind.Fill);
        }

        if (tick is not null)
        {
            strategy.OnTick(context, tick);
        }

        strategy.OnEvaluate(context, StrategyEventKind.Tick);
    }

    private static void Settle(SimulatedExecutionVenue venue, ResearchStrategyContext context, Bar bar, int index)
    {
        var desired = Dedupe(context.Desired);
        var next = desired.Where(order => order.Timing == OrderTiming.NextBar).ToArray();
        var close = desired.Where(order => order.Timing == OrderTiming.ThisBarOnClose).ToArray();
        venue.ProcessProtection(bar, index, context.StopLossCurrency, context.ProfitTargetCurrency);
        venue.FillAtClose(close, bar, index);
        var intents = OrderIntentReconciler.Diff(venue.Working, next);
        venue.ApplyIntents(intents, bar.Timestamp, index);
    }

    private static void Publish(ResearchStrategyContext context, SimulatedExecutionVenue venue, AlignedBar aligned)
    {
        context.BeginBar(aligned);
        var position = venue.Position;
        context.MarketPosition = position.IsFlat ? PositionSide.Flat : position.Side;
        context.CurrentContracts = position.Quantity;
        context.EntryPrice = position.IsFlat ? 0 : position.AveragePrice;
        context.OpenPositionProfit = position.IsFlat
            ? 0
            : TradeMath.ProfitCurrency(position.Side, position.AveragePrice, aligned.Primary.Close, position.Quantity, context.Instrument.PointValue);
    }

    private static bool IsReady(IStrategy strategy, MultiDataSeries data, AlignedBar bar)
    {
        foreach (var stream in data.Streams)
        {
            var required = Math.Max(stream.MaxBarsBack, strategy.MaxBarsBack(stream.Index));
            if (bar.Streams[stream.Index].ClosedCount <= required)
            {
                return false;
            }
        }

        return true;
    }

    private static List<DesiredOrder> Dedupe(IReadOnlyList<DesiredOrder> orders)
    {
        var map = new Dictionary<string, DesiredOrder>(StringComparer.Ordinal);
        foreach (var order in orders)
        {
            map[$"{order.SignalName}|{order.Action}|{order.Type}|{order.Timing}"] = order;
        }

        return map.Values.ToList();
    }

    private static BacktestReport BuildReport(
        string name,
        ResearchConfig config,
        SimulatedExecutionVenue venue,
        IReadOnlyList<AlignedBar> aligned,
        Instrument instrument)
    {
        var trades = venue.Trades.ToArray();
        var equity = new List<EquityPoint>();
        if (aligned.Count > 0)
        {
            equity.Add(new EquityPoint(aligned[0].Primary.Timestamp, config.InitialCapital));
        }

        var running = config.InitialCapital;
        foreach (var trade in trades)
        {
            running += trade.Profit;
            equity.Add(new EquityPoint(trade.ExitTime, running));
        }

        var grossProfit = trades.Where(trade => trade.Profit > 0).Sum(trade => trade.Profit);
        var grossLoss = trades.Where(trade => trade.Profit < 0).Sum(trade => -trade.Profit);
        var net = trades.Sum(trade => trade.Profit);
        var open = 0d;
        if (!venue.Position.IsFlat && aligned.Count > 0)
        {
            open = TradeMath.ProfitCurrency(
                venue.Position.Side,
                venue.Position.AveragePrice,
                aligned[^1].Primary.Close,
                venue.Position.Quantity,
                instrument.PointValue);
        }
        var backtestConfig = new BacktestConfig
        {
            InitialCapital = config.InitialCapital,
            CommissionPerContractPerSide = config.Costs.CommissionPerSidePerLot,
            SlippagePoints = config.Costs.SlippagePoints,
            MaxEntriesPerDirection = config.MaxEntriesPerDirection,
            IntrabarOrderGeneration = config.IntrabarOrderGeneration,
            Session = config.Session,
        };
        return new BacktestReport(
            name,
            backtestConfig,
            trades,
            venue.Markers.ToArray(),
            [],
            venue.Fills.ToArray(),
            equity,
            net,
            grossProfit,
            grossLoss,
            MaxDrawdown(equity),
            config.InitialCapital + net,
            trades.Count(trade => trade.Profit > 0),
            trades.Count(trade => trade.Profit < 0))
        {
            OpenPositionProfit = open,
        };
    }

    private static double MaxDrawdown(IReadOnlyList<EquityPoint> equity)
    {
        var peak = double.NegativeInfinity;
        var max = 0d;
        foreach (var point in equity)
        {
            peak = Math.Max(peak, point.Equity);
            max = Math.Max(max, peak - point.Equity);
        }

        return double.IsNegativeInfinity(peak) ? 0 : max;
    }
}

public sealed class ResearchStrategyContext : IStrategyContext
{
    private readonly MultiDataSeries _data;
    private readonly ResearchConfig _config;
    private readonly CalendarDayCalculator _days;
    private readonly bool _allowIntrabarOrders;
    private AlignedBar? _aligned;

    public ResearchStrategyContext(MultiDataSeries data, ResearchConfig config, CalendarDayCalculator days, bool allowIntrabarOrders)
    {
        _data = data;
        _config = config;
        _days = days;
        _allowIntrabarOrders = allowIntrabarOrders;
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

    public double OpenPositionProfit { get; set; }

    public double? StopLossCurrency { get; private set; }

    public double? ProfitTargetCurrency { get; private set; }

    public List<DesiredOrder> Desired { get; } = [];

    public IReadOnlyList<double> ClosedProfits { get; set; } = [];

    public IReadOnlyList<Bar> Bars(int dataStream = 1)
    {
        var count = Snapshot(dataStream).ClosedCount;
        return _data.Require(dataStream).Bars.Take(count).ToArray();
    }

    public Bar Bar(int dataStream = 1, int barsBack = 0)
    {
        var snapshot = Snapshot(dataStream);
        if (barsBack < 0 || barsBack >= snapshot.ClosedCount)
        {
            throw new ArgumentOutOfRangeException(nameof(barsBack));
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

    public double PositionProfit(int tradesAgo)
    {
        if (tradesAgo <= 0 || tradesAgo > ClosedProfits.Count)
        {
            return 0;
        }

        return ClosedProfits[^tradesAgo];
    }

    public int ExitsToday() => 0;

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
        EnsureOrders();
        StopLossCurrency = amountCurrency;
    }

    public void SetProfitTarget(double amountCurrency)
    {
        EnsureOrders();
        ProfitTargetCurrency = amountCurrency;
    }

    public void BeginBar(AlignedBar aligned)
    {
        _aligned = aligned;
        CurrentBarIndex = aligned.PrimaryIndex;
        Time = aligned.Primary.Timestamp;
    }

    public void BeginOrders()
    {
        Desired.Clear();
        StopLossCurrency = null;
        ProfitTargetCurrency = null;
    }

    private DataStreamSnapshot Snapshot(int dataStream)
    {
        if (_aligned is null || !_aligned.Streams.TryGetValue(dataStream, out var snapshot))
        {
            throw new KeyNotFoundException($"Data{dataStream} is not loaded.");
        }

        return snapshot;
    }

    private void Queue(OrderAction action, string signalName, int contracts, OrderRequest request)
    {
        EnsureOrders();
        if (contracts <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(contracts));
        }

        if (request.Type is OrderType.Stop or OrderType.Limit && request.Price is null)
        {
            throw new ArgumentException("Stop and limit orders require a price.");
        }

        double? price = request.Price is null ? null : Instrument.RoundToTick(request.Price.Value);
        Desired.Add(new DesiredOrder(signalName.Trim(), action, request.Type, request.Timing, contracts, price));
    }

    private void EnsureOrders()
    {
        if (Phase == StrategyPhase.BarClose)
        {
            return;
        }

        if (Phase == StrategyPhase.Tick && _allowIntrabarOrders)
        {
            return;
        }

        throw new InvalidOperationException("Orders can be submitted from OnBarClose, or from OnTick when IOG is on.");
    }
}
