using AlgoTrader.Application.Abstractions;
using AlgoTrader.Domain.Market;
using AlgoTrader.Domain.Pricing;
using AlgoTrader.Domain.Trading;

namespace AlgoTrader.Application.Execution;

/// <summary>
/// Backtest <see cref="IExecutionVenue"/>. Position, costs, and protective stops live here
/// so a later live venue can honor the same intents.
/// </summary>
public sealed class SimulatedExecutionVenue : IExecutionVenue
{
    private readonly Instrument _instrument;
    private readonly CostSchedule _costs;
    private readonly int _maxEntries;
    private readonly List<WorkingOrder> _working = [];
    private readonly List<TradeRecord> _trades = [];
    private readonly List<StrategySignal> _markers = [];
    private readonly List<Fill> _fills = [];
    private OpenLot? _lot;
    private int _nextId = 1;
    private int _nextTrade = 1;
    private double _cumulative;

    public SimulatedExecutionVenue(Instrument instrument, CostSchedule costs, int maxEntriesPerDirection = 1)
    {
        _instrument = instrument;
        _costs = costs;
        if (maxEntriesPerDirection < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(maxEntriesPerDirection));
        }

        _maxEntries = maxEntriesPerDirection;
    }

    public string Name => "FillSimulator";

    public Position Position => _lot is null
        ? Position.Flat
        : new Position(_lot.Side, _lot.Quantity, _lot.AveragePrice);

    public IReadOnlyList<WorkingOrder> Working => _working;

    public IReadOnlyList<TradeRecord> Trades => _trades;

    public IReadOnlyList<StrategySignal> Markers => _markers;

    public IReadOnlyList<Fill> Fills => _fills;

    public void ApplyIntents(IReadOnlyList<OrderIntent> intents, DateTimeOffset time, int barIndex)
    {
        ArgumentNullException.ThrowIfNull(intents);
        _ = time;
        _ = barIndex;
        foreach (var intent in intents)
        {
            switch (intent.Change)
            {
                case IntentChange.Submit:
                    _working.Add(new WorkingOrder { Id = _nextId++, Spec = intent.Order });
                    break;
                case IntentChange.Amend:
                    var amend = _working.First(order => order.Id == intent.WorkingId);
                    amend.Spec = intent.Order;
                    break;
                case IntentChange.Cancel:
                    _working.RemoveAll(order => order.Id == intent.WorkingId);
                    break;
            }
        }
    }

    public void ProcessBar(Bar bar, int barIndex)
    {
        var pending = _working.ToArray();
        foreach (var order in pending)
        {
            if (order.Spec.Timing != OrderTiming.NextBar)
            {
                continue;
            }

            var decision = FillSimulator.OnBar(order.Spec, bar);
            if (!decision.Filled)
            {
                continue;
            }

            var price = _costs.Slip(order.Spec.Action, decision.Price, _instrument.TickSize);
            if (Apply(order.Spec, price, bar.Timestamp, barIndex))
            {
                _working.RemoveAll(item => item.Id == order.Id);
            }
        }
    }

    public void ProcessPrice(double? previous, double price, DateTimeOffset time, int barIndex)
    {
        var pending = _working.ToArray();
        foreach (var order in pending)
        {
            if (order.Spec.Timing != OrderTiming.NextBar)
            {
                continue;
            }

            var decision = FillSimulator.OnStep(order.Spec, previous, price);
            if (!decision.Filled)
            {
                continue;
            }

            var slipped = _costs.Slip(order.Spec.Action, decision.Price, _instrument.TickSize);
            if (Apply(order.Spec, slipped, time, barIndex))
            {
                _working.RemoveAll(item => item.Id == order.Id);
            }
        }
    }

    public void FillAtClose(IReadOnlyList<DesiredOrder> orders, Bar bar, int barIndex)
    {
        foreach (var order in orders)
        {
            if (order.Timing != OrderTiming.ThisBarOnClose)
            {
                continue;
            }

            var price = _costs.Slip(order.Action, bar.Close, _instrument.TickSize);
            Apply(order, price, bar.Timestamp, barIndex);
        }
    }

    public void ProcessProtection(Bar bar, int barIndex, double? stopLossCurrency, double? profitTargetCurrency)
    {
        if (_lot is null)
        {
            return;
        }

        if (stopLossCurrency is not > 0 && profitTargetCurrency is not > 0)
        {
            return;
        }

        double? stop = null;
        double? target = null;
        if (stopLossCurrency is > 0)
        {
            var points = PriceMath.CurrencyToPoints(stopLossCurrency.Value, _instrument.PointValue, _lot.Quantity);
            stop = _lot.Side == PositionSide.Long
                ? _instrument.RoundToTick(_lot.AveragePrice - points)
                : _instrument.RoundToTick(_lot.AveragePrice + points);
        }

        if (profitTargetCurrency is > 0)
        {
            var points = PriceMath.CurrencyToPoints(profitTargetCurrency.Value, _instrument.PointValue, _lot.Quantity);
            target = _lot.Side == PositionSide.Long
                ? _instrument.RoundToTick(_lot.AveragePrice + points)
                : _instrument.RoundToTick(_lot.AveragePrice - points);
        }

        if (!FillSimulator.TryProtection(_lot.Side, bar, stop, target, out var raw, out var reason))
        {
            return;
        }

        var action = _lot.Side == PositionSide.Long ? OrderAction.Sell : OrderAction.BuyToCover;
        var price = _costs.Slip(action, raw, _instrument.TickSize);
        Apply(new DesiredOrder(reason, action, OrderType.Market, OrderTiming.ThisBarOnClose, _lot.Quantity, price), price, bar.Timestamp, barIndex);
    }

    private bool Apply(DesiredOrder order, double price, DateTimeOffset time, int barIndex)
    {
        switch (order.Action)
        {
            case OrderAction.Buy:
                return Enter(PositionSide.Long, order, price, time, barIndex);
            case OrderAction.SellShort:
                return Enter(PositionSide.Short, order, price, time, barIndex);
            case OrderAction.Sell:
                return Exit(order, price, time, barIndex);
            case OrderAction.BuyToCover:
                return Exit(order, price, time, barIndex);
            default:
                return false;
        }
    }

    private bool Enter(PositionSide side, DesiredOrder order, double price, DateTimeOffset time, int barIndex)
    {
        if (_lot is not null && _lot.Side != side)
        {
            Exit(new DesiredOrder(order.SignalName, side == PositionSide.Long ? OrderAction.BuyToCover : OrderAction.Sell, OrderType.Market, order.Timing, _lot.Quantity, price), price, time, barIndex);
        }

        if (_lot is not null && _lot.Side == side)
        {
            if (_lot.Entries >= _maxEntries)
            {
                return false;
            }

            var addedCost = _costs.SideTotal(price, _instrument.PointValue, order.Quantity);
            var totalQty = _lot.Quantity + order.Quantity;
            _lot.AveragePrice = ((_lot.AveragePrice * _lot.Quantity) + (price * order.Quantity)) / totalQty;
            _lot.Quantity = totalQty;
            _lot.EntryCost += addedCost;
            _lot.Entries++;
            RecordFill(order, price, time, barIndex, addedCost, SignalMarkerKind.Entry, side);
            return true;
        }

        var cost = _costs.SideTotal(price, _instrument.PointValue, order.Quantity);
        _lot = new OpenLot
        {
            Side = side,
            Quantity = order.Quantity,
            AveragePrice = price,
            EntryCost = cost,
            Entries = 1,
            EntrySignal = order.SignalName,
            EntryTime = time,
            EntryOrderNumber = _nextId,
        };
        RecordFill(order, price, time, barIndex, cost, SignalMarkerKind.Entry, side);
        return true;
    }

    private bool Exit(DesiredOrder order, double price, DateTimeOffset time, int barIndex)
    {
        if (_lot is null || _lot.Quantity == 0)
        {
            return false;
        }

        var closingLong = order.Action == OrderAction.Sell;
        if (closingLong && _lot.Side != PositionSide.Long)
        {
            return false;
        }

        if (!closingLong && order.Action == OrderAction.BuyToCover && _lot.Side != PositionSide.Short)
        {
            return false;
        }

        var quantity = Math.Min(order.Quantity, _lot.Quantity);
        var exitCost = _costs.SideTotal(price, _instrument.PointValue, quantity);
        var entryAlloc = _lot.EntryCost * quantity / _lot.Quantity;
        var gross = TradeMath.ProfitCurrency(_lot.Side, _lot.AveragePrice, price, quantity, _instrument.PointValue);
        var profit = gross - entryAlloc - exitCost;
        _cumulative += profit;
        var notional = _lot.AveragePrice * _instrument.PointValue * quantity;
        var fraction = notional == 0 ? 0 : profit / notional;
        _trades.Add(new TradeRecord(
            _nextTrade++,
            _lot.EntryOrderNumber,
            _nextId,
            _lot.Side,
            _lot.EntrySignal,
            order.SignalName,
            _lot.EntryTime,
            time,
            _lot.AveragePrice,
            price,
            quantity,
            profit,
            fraction,
            _cumulative,
            0,
            0));
        RecordFill(order, price, time, barIndex, exitCost, SignalMarkerKind.Exit, _lot.Side);
        _lot.EntryCost -= entryAlloc;
        _lot.Quantity -= quantity;
        if (_lot.Quantity == 0)
        {
            _lot = null;
        }

        return true;
    }

    private void RecordFill(DesiredOrder order, double price, DateTimeOffset time, int barIndex, double cost, SignalMarkerKind kind, PositionSide side)
    {
        _fills.Add(new Fill(_nextId.ToString(), order.SignalName, order.Action, time, price, order.Quantity, cost, barIndex, order.IntentId));
        _markers.Add(new StrategySignal(order.SignalName, kind, side, time, price, barIndex));
    }

    private sealed class OpenLot
    {
        public PositionSide Side { get; set; }

        public int Quantity { get; set; }

        public double AveragePrice { get; set; }

        public double EntryCost { get; set; }

        public int Entries { get; set; }

        public string EntrySignal { get; set; } = string.Empty;

        public DateTimeOffset EntryTime { get; set; }

        public int EntryOrderNumber { get; set; }
    }
}
