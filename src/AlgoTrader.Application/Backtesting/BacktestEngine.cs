using AlgoTrader.Application.Abstractions;
using AlgoTrader.Application.Market;
using AlgoTrader.Domain.Backtest;
using AlgoTrader.Domain.Market;
using AlgoTrader.Domain.Pricing;
using AlgoTrader.Domain.Trading;

namespace AlgoTrader.Application.Backtesting;

/// <summary>
/// Bar-close backtest (MultiCharts IOG / 細部資料 off, traditional touch fills).
/// Per bar:
/// 1. Fill next-bar orders left by the previous calculation. Unfilled stops and limits expire.
/// 2. Run <see cref="IStrategy.OnBarClose"/>.
/// 3. If SetStopLoss / SetProfitTarget were called, match them against this bar only, then drop them.
/// 4. Fill "this bar on close" orders at the close.
/// 5. Hold next-bar orders for the following bar.
/// "This bar on close" is applied before those next-bar orders can fill.
/// </summary>
public sealed class BacktestEngine : IBacktestEngine
{
    private readonly IMultiDataSynchronizer _synchronizer;

    public BacktestEngine(IMultiDataSynchronizer synchronizer)
    {
        _synchronizer = synchronizer;
    }

    public BacktestReport Run(IStrategy strategy, MultiDataSeries data, BacktestConfig config)
    {
        ArgumentNullException.ThrowIfNull(strategy);
        ArgumentNullException.ThrowIfNull(data);
        ArgumentNullException.ThrowIfNull(config);
        config.EnsureValid();

        var instrument = data.Primary.Instrument;
        var aligned = _synchronizer.Align(data);
        var days = new CalendarDayCalculator(data.Primary.Bars);
        var orders = new List<Order>();
        var context = new BacktestStrategyContext(data, config, days, orders);

        context.Phase = StrategyPhase.Init;
        strategy.OnInit(context);

        var trades = new List<TradeRecord>();
        var signals = new List<StrategySignal>();
        var fills = new List<Fill>();

        OpenPosition? position = null;
        var resting = new List<PendingStrategyOrder>();
        var cumulative = 0d;
        var nextTradeNumber = 1;

        for (var i = 0; i < aligned.Count; i++)
        {
            var bar = aligned[i];
            context.BeginBar(bar);
            PublishPosition(context, position);

            if (!IsReady(strategy, data, bar))
            {
                continue;
            }

            foreach (var order in resting)
            {
                if (TryRestingFill(order, bar.Primary, out var price))
                {
                    position = ApplyFill(
                        position, order, price, bar.Primary.Timestamp, i, instrument, config,
                        trades, signals, fills, ref cumulative, ref nextTradeNumber);
                    PublishPosition(context, position);
                }
            }

            resting.Clear();
            if (position is not null)
            {
                position.MarkBar(bar.Primary, instrument);
            }

            if (config.IntrabarOrderGeneration)
            {
                DeliverTicks(strategy, context, data, i);
            }

            context.ClosedProfits = trades.Select(trade => trade.Profit).ToArray();
            context.TodayExits = fills.Count(fill =>
                fill.Action is OrderAction.Sell or OrderAction.BuyToCover &&
                DateOnly.FromDateTime(fill.Time.DateTime) == bar.Primary.CalendarDate);
            context.OpenPositionProfit = Unrealized(position, bar.Primary.Close, instrument);
            context.Phase = StrategyPhase.BarClose;
            strategy.OnBarClose(context);

            var protection = new BarScopedProtection(i, context.StopLossCurrency, context.ProfitTargetCurrency);
            if (protection.IsActiveOn(i) && protection.HasOrder && position is not null)
            {
                if (TryProtectionFill(position, protection, bar.Primary, instrument, out var exitPrice, out var reason))
                {
                    var exit = new PendingStrategyOrder
                    {
                        Id = $"p{i}",
                        SignalName = reason,
                        Action = position.Side == PositionSide.Long ? OrderAction.Sell : OrderAction.BuyToCover,
                        Quantity = position.Quantity,
                        Timing = OrderTiming.ThisBarOnClose,
                        Type = OrderType.Market,
                        TriggerPrice = exitPrice,
                    };
                    position = ApplyFill(
                        position, exit, exitPrice, bar.Primary.Timestamp, i, instrument, config,
                        trades, signals, fills, ref cumulative, ref nextTradeNumber);
                    PublishPosition(context, position);
                }
            }

            foreach (var order in context.Pending.Where(o => o.Timing == OrderTiming.ThisBarOnClose))
            {
                position = ApplyFill(
                    position, order, bar.Primary.Close, bar.Primary.Timestamp, i, instrument, config,
                    trades, signals, fills, ref cumulative, ref nextTradeNumber);
                PublishPosition(context, position);
            }

            resting = context.Pending.Where(o => o.Timing == OrderTiming.NextBar).ToList();
        }

        var equity = BuildEquity(aligned, trades, config.InitialCapital);
        var grossProfit = trades.Where(t => t.Profit > 0).Sum(t => t.Profit);
        var grossLoss = trades.Where(t => t.Profit < 0).Sum(t => -t.Profit);
        var net = trades.Sum(t => t.Profit);
        var ending = config.InitialCapital + net;
        var lastClose = aligned.Count == 0 ? 0d : aligned[^1].Primary.Close;
        return new BacktestReport(
            strategy.Name,
            config,
            trades,
            signals,
            orders,
            fills,
            equity,
            net,
            grossProfit,
            grossLoss,
            MaxDrawdown(equity),
            ending,
            trades.Count(t => t.Profit > 0),
            trades.Count(t => t.Profit < 0))
        {
            OpenPositionProfit = Unrealized(position, lastClose, instrument),
        };
    }

    private static void DeliverTicks(IStrategy strategy, BacktestStrategyContext context, MultiDataSeries data, int barIndex)
    {
        var bar = data.Primary.Bars[barIndex];
        var from = barIndex == 0 ? DateTimeOffset.MinValue : data.Primary.Bars[barIndex - 1].Timestamp;
        context.Phase = StrategyPhase.Tick;
        foreach (var tick in data.Ticks)
        {
            if (tick.Timestamp > from && tick.Timestamp <= bar.Timestamp)
            {
                strategy.OnTick(context, tick);
            }
        }
    }

    private static bool IsReady(IStrategy strategy, MultiDataSeries data, AlignedBar bar)
    {
        foreach (var stream in data.Streams)
        {
            var required = Math.Max(stream.MaxBarsBack, strategy.MaxBarsBack(stream.Index));
            var closed = bar.Streams[stream.Index].ClosedCount;
            if (closed <= required)
            {
                return false;
            }
        }

        return true;
    }

    private static bool TryRestingFill(PendingStrategyOrder order, Bar bar, out double price)
    {
        price = 0;
        switch (order.Type)
        {
            case OrderType.Market:
                price = bar.Open;
                return true;
            case OrderType.Stop:
                return TryStop(order.Action, bar, order.TriggerPrice!.Value, out price);
            case OrderType.Limit:
                return TryLimit(order.Action, bar, order.TriggerPrice!.Value, out price);
            default:
                return false;
        }
    }

    private static bool TryProtectionFill(
        OpenPosition position,
        BarScopedProtection protection,
        Bar bar,
        Instrument instrument,
        out double price,
        out string reason)
    {
        price = 0;
        reason = string.Empty;
        double? stop = null;
        double? target = null;
        if (protection.StopLossCurrency is > 0)
        {
            var points = PriceMath.CurrencyToPoints(protection.StopLossCurrency.Value, instrument.PointValue, position.Quantity);
            stop = position.Side == PositionSide.Long
                ? instrument.RoundToTick(position.AveragePrice - points)
                : instrument.RoundToTick(position.AveragePrice + points);
        }

        if (protection.ProfitTargetCurrency is > 0)
        {
            var points = PriceMath.CurrencyToPoints(protection.ProfitTargetCurrency.Value, instrument.PointValue, position.Quantity);
            target = position.Side == PositionSide.Long
                ? instrument.RoundToTick(position.AveragePrice + points)
                : instrument.RoundToTick(position.AveragePrice - points);
        }

        if (stop is double stopPrice && TouchedAdverse(position.Side, bar, stopPrice))
        {
            price = AdverseFill(position.Side, bar, stopPrice);
            reason = "Stop Loss";
            return true;
        }

        if (target is double targetPrice && TouchedFavorable(position.Side, bar, targetPrice))
        {
            price = FavorableFill(position.Side, bar, targetPrice);
            reason = "Profit Target";
            return true;
        }

        return false;
    }

    private static bool TryStop(OrderAction action, Bar bar, double trigger, out double price)
    {
        var buying = action is OrderAction.Buy or OrderAction.BuyToCover;
        if (buying)
        {
            if (bar.Open >= trigger)
            {
                price = bar.Open;
                return true;
            }

            if (bar.High >= trigger)
            {
                price = trigger;
                return true;
            }
        }
        else if (bar.Open <= trigger)
        {
            price = bar.Open;
            return true;
        }
        else if (bar.Low <= trigger)
        {
            price = trigger;
            return true;
        }

        price = 0;
        return false;
    }

    private static bool TryLimit(OrderAction action, Bar bar, double trigger, out double price)
    {
        var buying = action is OrderAction.Buy or OrderAction.BuyToCover;
        if (buying)
        {
            if (bar.Open <= trigger)
            {
                price = bar.Open;
                return true;
            }

            if (bar.Low <= trigger)
            {
                price = trigger;
                return true;
            }
        }
        else if (bar.Open >= trigger)
        {
            price = bar.Open;
            return true;
        }
        else if (bar.High >= trigger)
        {
            price = trigger;
            return true;
        }

        price = 0;
        return false;
    }

    private static bool TouchedAdverse(PositionSide side, Bar bar, double stop) =>
        side == PositionSide.Long ? bar.Open <= stop || bar.Low <= stop : bar.Open >= stop || bar.High >= stop;

    private static bool TouchedFavorable(PositionSide side, Bar bar, double target) =>
        side == PositionSide.Long ? bar.Open >= target || bar.High >= target : bar.Open <= target || bar.Low <= target;

    private static double AdverseFill(PositionSide side, Bar bar, double stop) =>
        side == PositionSide.Long
            ? bar.Open <= stop ? bar.Open : stop
            : bar.Open >= stop ? bar.Open : stop;

    private static double FavorableFill(PositionSide side, Bar bar, double target) =>
        side == PositionSide.Long
            ? bar.Open >= target ? bar.Open : target
            : bar.Open <= target ? bar.Open : target;

    private static OpenPosition? ApplyFill(
        OpenPosition? position,
        PendingStrategyOrder order,
        double rawPrice,
        DateTimeOffset time,
        int barIndex,
        Instrument instrument,
        BacktestConfig config,
        List<TradeRecord> trades,
        List<StrategySignal> signals,
        List<Fill> fills,
        ref double cumulative,
        ref int nextTradeNumber)
    {
        var price = Adjust(order.Action, rawPrice, instrument, config);
        switch (order.Action)
        {
            case OrderAction.Buy:
                if (position?.Side == PositionSide.Short)
                {
                    position = Close(position, order, price, time, barIndex, instrument, config, trades, signals, fills, position.Quantity, ref cumulative, ref nextTradeNumber);
                }

                if (position?.Side == PositionSide.Long)
                {
                    if (position.Entries >= config.MaxEntriesPerDirection)
                    {
                        return position;
                    }

                    Add(position, order, price, time, barIndex, instrument, config, signals, fills);
                    return position;
                }

                return Open(PositionSide.Long, order, price, time, barIndex, instrument, config, signals, fills);
            case OrderAction.SellShort:
                if (position?.Side == PositionSide.Long)
                {
                    position = Close(position, order, price, time, barIndex, instrument, config, trades, signals, fills, position.Quantity, ref cumulative, ref nextTradeNumber);
                }

                if (position?.Side == PositionSide.Short)
                {
                    if (position.Entries >= config.MaxEntriesPerDirection)
                    {
                        return position;
                    }

                    Add(position, order, price, time, barIndex, instrument, config, signals, fills);
                    return position;
                }

                return Open(PositionSide.Short, order, price, time, barIndex, instrument, config, signals, fills);
            case OrderAction.Sell:
                if (position?.Side != PositionSide.Long)
                {
                    return position;
                }

                return Close(position, order, price, time, barIndex, instrument, config, trades, signals, fills, Math.Min(order.Quantity, position.Quantity), ref cumulative, ref nextTradeNumber);
            case OrderAction.BuyToCover:
                if (position?.Side != PositionSide.Short)
                {
                    return position;
                }

                return Close(position, order, price, time, barIndex, instrument, config, trades, signals, fills, Math.Min(order.Quantity, position.Quantity), ref cumulative, ref nextTradeNumber);
            default:
                return position;
        }
    }

    private static OpenPosition Open(
        PositionSide side,
        PendingStrategyOrder order,
        double price,
        DateTimeOffset time,
        int barIndex,
        Instrument instrument,
        BacktestConfig config,
        List<StrategySignal> signals,
        List<Fill> fills)
    {
        fills.Add(new Fill(order.Id, order.SignalName, order.Action, time, price, order.Quantity, Commission(config, order.Quantity), barIndex));
        signals.Add(new StrategySignal(order.SignalName, SignalMarkerKind.Entry, side, time, price, barIndex));
        return new OpenPosition
        {
            Side = side,
            Quantity = order.Quantity,
            AveragePrice = price,
            Entries = 1,
            EntrySignal = order.SignalName,
            EntryTime = time,
            EntryOrderNumber = int.Parse(order.Id, System.Globalization.CultureInfo.InvariantCulture),
            ExtremeHigh = price,
            ExtremeLow = price,
        };
    }

    private static void Add(
        OpenPosition position,
        PendingStrategyOrder order,
        double price,
        DateTimeOffset time,
        int barIndex,
        Instrument instrument,
        BacktestConfig config,
        List<StrategySignal> signals,
        List<Fill> fills)
    {
        var total = position.Quantity + order.Quantity;
        position.AveragePrice = ((position.AveragePrice * position.Quantity) + (price * order.Quantity)) / total;
        position.Quantity = total;
        position.Entries++;
        position.ExtremeHigh = Math.Max(position.ExtremeHigh, price);
        position.ExtremeLow = Math.Min(position.ExtremeLow, price);
        fills.Add(new Fill(order.Id, order.SignalName, order.Action, time, price, order.Quantity, Commission(config, order.Quantity), barIndex));
        signals.Add(new StrategySignal(order.SignalName, SignalMarkerKind.Entry, position.Side, time, price, barIndex));
    }

    private static OpenPosition? Close(
        OpenPosition position,
        PendingStrategyOrder order,
        double price,
        DateTimeOffset time,
        int barIndex,
        Instrument instrument,
        BacktestConfig config,
        List<TradeRecord> trades,
        List<StrategySignal> signals,
        List<Fill> fills,
        int quantity,
        ref double cumulative,
        ref int nextTradeNumber)
    {
        position.ExtremeHigh = Math.Max(position.ExtremeHigh, price);
        position.ExtremeLow = Math.Min(position.ExtremeLow, price);
        position.RecalculateExcursions(instrument);

        var gross = TradeMath.ProfitCurrency(position.Side, position.AveragePrice, price, quantity, instrument.PointValue);
        var commission = Commission(config, quantity) * 2d;
        var tax = config.TransactionTaxRate * instrument.PointValue * quantity * (position.AveragePrice + price);
        var profit = gross - commission - tax;
        cumulative += profit;
        var fractionDenominator = position.AveragePrice * instrument.PointValue * quantity;
        var fraction = fractionDenominator == 0 ? 0 : profit / fractionDenominator;
        var entryOrder = position.EntryOrderNumber;
        var exitOrder = int.TryParse(order.Id, out var parsed) ? parsed : entryOrder;
        trades.Add(new TradeRecord(
            nextTradeNumber++,
            entryOrder,
            exitOrder,
            position.Side,
            position.EntrySignal,
            order.SignalName,
            position.EntryTime,
            time,
            position.AveragePrice,
            price,
            quantity,
            profit,
            fraction,
            cumulative,
            position.MaxFavorableExcursion,
            position.MaxAdverseExcursion));
        fills.Add(new Fill(order.Id, order.SignalName, order.Action, time, price, quantity, Commission(config, quantity), barIndex));
        signals.Add(new StrategySignal(order.SignalName, SignalMarkerKind.Exit, position.Side, time, price, barIndex));

        position.Quantity -= quantity;
        if (position.Quantity > 0)
        {
            return position;
        }

        return null;
    }

    private static double Adjust(OrderAction action, double price, Instrument instrument, BacktestConfig config)
    {
        var slipped = action is OrderAction.Buy or OrderAction.BuyToCover
            ? price + config.SlippagePoints
            : price - config.SlippagePoints;
        return instrument.RoundToTick(slipped);
    }

    private static double Commission(BacktestConfig config, int quantity) =>
        config.CommissionPerContractPerSide * quantity;

    private static double Unrealized(OpenPosition? position, double close, Instrument instrument)
    {
        if (position is null || position.Quantity == 0)
        {
            return 0;
        }

        return TradeMath.ProfitCurrency(position.Side, position.AveragePrice, close, position.Quantity, instrument.PointValue);
    }

    private static void PublishPosition(BacktestStrategyContext context, OpenPosition? position)
    {
        if (position is null || position.Quantity == 0)
        {
            context.MarketPosition = PositionSide.Flat;
            context.CurrentContracts = 0;
            context.EntryPrice = 0;
            return;
        }

        context.MarketPosition = position.Side;
        context.CurrentContracts = position.Quantity;
        context.EntryPrice = position.AveragePrice;
    }

    private static List<EquityPoint> BuildEquity(IReadOnlyList<AlignedBar> aligned, IReadOnlyList<TradeRecord> trades, double initialCapital)
    {
        var equity = new List<EquityPoint>();
        if (aligned.Count > 0)
        {
            equity.Add(new EquityPoint(aligned[0].Primary.Timestamp, initialCapital));
        }

        var running = initialCapital;
        foreach (var trade in trades)
        {
            running += trade.Profit;
            equity.Add(new EquityPoint(trade.ExitTime, running));
        }

        return equity;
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

        return max < 0 || double.IsNegativeInfinity(peak) ? 0 : max;
    }

    private sealed class OpenPosition
    {
        public PositionSide Side { get; set; }

        public int Quantity { get; set; }

        public double AveragePrice { get; set; }

        public int Entries { get; set; }

        public string EntrySignal { get; set; } = string.Empty;

        public DateTimeOffset EntryTime { get; set; }

        public int EntryOrderNumber { get; set; }

        public double ExtremeHigh { get; set; }

        public double ExtremeLow { get; set; }

        public double MaxFavorableExcursion { get; private set; }

        public double MaxAdverseExcursion { get; private set; }

        public void MarkBar(Bar bar, Instrument instrument)
        {
            ExtremeHigh = Math.Max(ExtremeHigh, bar.High);
            ExtremeLow = Math.Min(ExtremeLow, bar.Low);
            RecalculateExcursions(instrument);
        }

        public void RecalculateExcursions(Instrument instrument)
        {
            var point = instrument.PointValue * Quantity;
            if (Side == PositionSide.Long)
            {
                MaxFavorableExcursion = Math.Max(0, (ExtremeHigh - AveragePrice) * point);
                MaxAdverseExcursion = Math.Min(0, (ExtremeLow - AveragePrice) * point);
            }
            else
            {
                MaxFavorableExcursion = Math.Max(0, (AveragePrice - ExtremeLow) * point);
                MaxAdverseExcursion = Math.Min(0, (AveragePrice - ExtremeHigh) * point);
            }
        }
    }
}
