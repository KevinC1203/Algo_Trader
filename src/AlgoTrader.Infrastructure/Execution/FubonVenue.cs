using AlgoTrader.Application.Abstractions;
using AlgoTrader.Application.Execution;
using AlgoTrader.Domain.Market;
using AlgoTrader.Domain.Trading;

namespace AlgoTrader.Infrastructure.Execution;

/// <summary>
/// Broker venue. Place and cancel go through <see cref="IFubonTradingClient"/> only when the live gate allows the test environment.
/// Paper mode keeps a local position and does not call the gateway.
/// </summary>
public sealed class FubonVenue : IExecutionVenue
{
    private readonly IFubonTradingClient _gateway;
    private readonly LiveTradingGate _gate;
    private readonly ILiveAuditLog _audit;
    private readonly List<WorkingOrder> _working = [];
    private readonly List<TradeRecord> _trades = [];
    private readonly List<StrategySignal> _markers = [];
    private Position _broker = Position.Flat;
    private Position _theoretical = Position.Flat;
    private int _nextId = 1;
    private bool _confirmLive;
    private string _account = "";
    private string _symbol = "TX";
    private string _lastReconcile = "";

    public TimeInForce TimeInForce { get; set; } = TimeInForce.Rod;

    public BrokerSession Session { get; set; } = BrokerSession.Day;

    /// <summary>When set, day hours map to the day session and the rest of the clock maps to night.</summary>
    public bool SessionFollowsClock { get; set; }

    public FubonVenue(IFubonTradingClient gateway, LiveTradingGate gate, ILiveAuditLog audit)
    {
        _gateway = gateway;
        _gate = gate;
        _audit = audit;
    }

    public string Name => "Fubon";

    public Position Position => _broker;

    public Position Theoretical => _theoretical;

    public IReadOnlyList<WorkingOrder> Working => _working;

    public IReadOnlyList<TradeRecord> Trades => _trades;

    public IReadOnlyList<StrategySignal> Markers => _markers;

    public void Arm(bool confirmLive, string account, string symbol)
    {
        _confirmLive = confirmLive;
        _account = account;
        _symbol = symbol;
    }

    public string Reconcile()
    {
        var drift = _broker.SignedQuantity - _theoretical.SignedQuantity;
        var action = drift == 0 ? "None" : "Review";
        var line = $"theoretical={_theoretical.SignedQuantity} broker={_broker.SignedQuantity} drift={drift} {action}";
        if (action != "None" && !string.Equals(line, _lastReconcile, StringComparison.Ordinal))
        {
            _audit.Append("reconcile", line);
            _lastReconcile = line;
        }

        if (action == "None")
        {
            _lastReconcile = "";
        }

        return action;
    }

    public void ApplyIntents(IReadOnlyList<OrderIntent> intents, DateTimeOffset time, int barIndex)
    {
        foreach (var intent in intents)
        {
            if (intent.Change == IntentChange.Cancel)
            {
                Cancel(intent.WorkingId, time);
                continue;
            }

            var order = intent.Order;
            _theoretical = ApplyTheoretical(_theoretical, order.Action, order.Quantity, order.Price ?? 0);
            _audit.Append("intent", $"{order.Action} {order.Quantity} {order.SignalName} @{order.Price}");
            if (!_gate.AllowBrokerOrders(_confirmLive, out var reason))
            {
                _audit.Append("reject", reason);
                continue;
            }

            var request = FubonOrderMapper.Map(order, _symbol, SessionFor(time), TimeInForce, $"tick-{_nextId}");
            var outcome = _gateway.PlaceOrder(request, _account);
            _audit.Append("order", outcome.Message ?? outcome.BrokerOrderId ?? "no id");
            if (outcome.Success)
            {
                _working.Add(new WorkingOrder { Id = _nextId++, Spec = order });
            }
        }

        _ = time;
        _ = barIndex;
    }

    public void CancelAll(DateTimeOffset time)
    {
        foreach (var order in _working.ToArray())
        {
            Cancel(order.Id, time);
        }
    }

    public void NoteBrokerFill(DateTimeOffset time, double price, int quantity, OrderAction action)
    {
        _broker = ApplyTheoretical(_broker, action, quantity, price);
        _audit.Append("fill", $"{action} {quantity} @{price} {time:O}");
    }

    public void ProcessBar(Bar bar, int barIndex)
    {
    }

    public void ProcessPrice(double? previous, double price, DateTimeOffset time, int barIndex)
    {
    }

    public void FillAtClose(IReadOnlyList<DesiredOrder> orders, Bar bar, int barIndex)
    {
    }

    public void ProcessProtection(Bar bar, int barIndex, double? stopLossCurrency, double? profitTargetCurrency)
    {
    }

    private void Cancel(int? workingId, DateTimeOffset time)
    {
        var order = _working.FirstOrDefault(item => item.Id == workingId);
        if (order is null)
        {
            return;
        }

        if (_gate.AllowBrokerOrders(_confirmLive, out _))
        {
            var outcome = _gateway.CancelOrder(workingId?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "", _account);
            _audit.Append("cancel", outcome.Message ?? "cancel");
        }
        else
        {
            _audit.Append("cancel", $"local cancel {workingId} at {time:O}");
        }

        _working.Remove(order);
    }

    private BrokerSession SessionFor(DateTimeOffset time)
    {
        if (!SessionFollowsClock)
        {
            return Session;
        }

        var local = time.ToOffset(TimeSpan.FromHours(8));
        var clock = TimeOnly.FromTimeSpan(local.TimeOfDay);
        var day = clock >= new TimeOnly(8, 45) && clock <= new TimeOnly(13, 45);
        return day ? BrokerSession.Day : BrokerSession.Night;
    }

    private static Position ApplyTheoretical(Position position, OrderAction action, int quantity, double price)
    {
        var signed = action is OrderAction.Buy or OrderAction.BuyToCover ? quantity : -quantity;
        var next = position.SignedQuantity + signed;
        if (next == 0)
        {
            return Position.Flat;
        }

        var side = next > 0 ? PositionSide.Long : PositionSide.Short;
        return new Position(side, Math.Abs(next), price <= 0 ? position.AveragePrice : price);
    }
}
