using AlgoTrader.Application.Abstractions;
using AlgoTrader.Domain.Market;
using AlgoTrader.Domain.Trading;

namespace AlgoTrader.Application.Execution;

/// <summary>
/// Live desired-state coordinator. Reconciles against working rows, routes through risk,
/// and tracks theoretical versus broker position.
/// </summary>
public sealed class LiveTradingCoordinator : ILiveTradingCoordinator
{
    private readonly Lock _gate = new();
    private readonly LiveOrderRouter _router;
    private readonly PreTradeRiskGuard _risk;
    private readonly IPositionSynchronizer _sync;
    private readonly IFubonTradingClient _fubon;
    private readonly IFubonSession _session;
    private readonly INotificationService _notify;
    private readonly List<LiveWorkingOrder> _working = [];
    private readonly List<RiskViolation> _violations = [];
    private readonly Dictionary<string, DesiredOrder> _orderSpecs = new(StringComparer.Ordinal);
    private readonly Instrument _instrument = Instrument.TaiwanIndexFutures;
    private int _nextWorkingId = 1;
    private bool _armed;
    private LiveTradingArmRequest? _arm;
    private Position _theoretical = Position.Flat;
    private Position? _broker;
    private double _dailyProfit;

    public LiveTradingCoordinator(
        LiveOrderRouter router,
        PreTradeRiskGuard risk,
        IPositionSynchronizer sync,
        IFubonTradingClient fubon,
        IFubonSession session,
        INotificationService notify)
    {
        _router = router;
        _risk = risk;
        _sync = sync;
        _fubon = fubon;
        _session = session;
        _notify = notify;
    }

    public LiveTradingSnapshot Snapshot
    {
        get
        {
            lock (_gate)
            {
                return BuildSnapshot();
            }
        }
    }

    public Task<LiveTradingSnapshot> ArmAsync(LiveTradingArmRequest request, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(request);
        lock (_gate)
        {
            _armed = true;
            _arm = request;
            if (request.RiskLimits is not null)
            {
                _risk.Configure(request.RiskLimits);
            }
        }

        return Task.FromResult(Snapshot);
    }

    public Task<LiveTradingSnapshot> DisarmAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_gate)
        {
            _armed = false;
            _arm = null;
            _working.Clear();
            _orderSpecs.Clear();
        }

        return Task.FromResult(Snapshot);
    }

    public async Task<LiveTradingSnapshot> ApplyDesiredAsync(
        IReadOnlyList<DesiredOrder> desired,
        double referencePrice,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(desired);
        LiveTradingArmRequest arm;
        IReadOnlyList<LiveWorkingOrder> workingCopy;
        int nextId;
        lock (_gate)
        {
            if (!_armed || _arm is null)
            {
                throw new InvalidOperationException("Live trading is not armed.");
            }

            arm = _arm;
            workingCopy = _working.ToArray();
            nextId = _nextWorkingId;
        }

        var domainWorking = workingCopy
            .Select(row => new WorkingOrder { Id = row.WorkingId, Spec = row.Spec })
            .ToArray();
        var intents = OrderIntentReconciler.Diff(domainWorking, desired);
        var context = new RiskCheckContext(_theoretical, _dailyProfit, referencePrice, _instrument.TickSize);
        var account = _session.Status.ActiveAccount;
        var result = await _router.ApplyAsync(
                intents,
                workingCopy,
                arm,
                context,
                account,
                nextId,
                DateTimeOffset.UtcNow,
                cancellationToken)
            .ConfigureAwait(false);

        lock (_gate)
        {
            foreach (var violation in result.Violations)
            {
                PushViolation(violation);
            }

            foreach (var row in result.Submitted)
            {
                _working.Add(row);
                _orderSpecs[row.BrokerOrderId] = row.Spec;
                _nextWorkingId = Math.Max(_nextWorkingId, row.WorkingId + 1);
            }

            foreach (var (workingId, spec) in result.Amended)
            {
                var index = _working.FindIndex(row => row.WorkingId == workingId);
                if (index >= 0)
                {
                    var existing = _working[index];
                    _working[index] = existing with { Spec = spec };
                    _orderSpecs[existing.BrokerOrderId] = spec;
                }
            }

            foreach (var cancelId in result.CancelledWorkingIds)
            {
                var row = _working.FirstOrDefault(item => item.WorkingId == cancelId);
                if (row is not null)
                {
                    _orderSpecs.Remove(row.BrokerOrderId);
                }

                _working.RemoveAll(item => item.WorkingId == cancelId);
            }
        }

        return Snapshot;
    }

    public Task<LiveTradingSnapshot> RefreshBrokerPositionAsync(Position brokerPosition, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(brokerPosition);
        lock (_gate)
        {
            _broker = brokerPosition;
            var recon = _sync.Reconcile(_theoretical, brokerPosition);
            if (!recon.InSync)
            {
                _ = _notify.NotifyAsync(
                    new Notification("position drift", recon.Detail, DateTimeOffset.UtcNow, "warn"),
                    cancellationToken);
            }
        }

        return Task.FromResult(Snapshot);
    }

    public void OnBrokerEvent(BrokerExecutionEvent brokerEvent)
    {
        ArgumentNullException.ThrowIfNull(brokerEvent);
        lock (_gate)
        {
            switch (brokerEvent.Kind)
            {
                case BrokerEventKind.Filled or BrokerEventKind.PartialFill:
                    if (brokerEvent.FillPrice is double price && brokerEvent.FillQuantity is int qty
                        && _orderSpecs.TryGetValue(brokerEvent.ClientOrderId, out var spec))
                    {
                        ApplyFill(spec.Action, price, qty);
                        _ = _notify.NotifyAsync(new Notification(
                            "fill",
                            $"{spec.SignalName} {qty} @ {price}",
                            brokerEvent.Time,
                            "info"));
                    }

                    if (brokerEvent.Kind == BrokerEventKind.Filled)
                    {
                        _working.RemoveAll(row => row.BrokerOrderId == brokerEvent.ClientOrderId);
                        _orderSpecs.Remove(brokerEvent.ClientOrderId);
                    }

                    break;
                case BrokerEventKind.Cancelled:
                    _working.RemoveAll(row => row.BrokerOrderId == brokerEvent.ClientOrderId);
                    _orderSpecs.Remove(brokerEvent.ClientOrderId);
                    break;
                case BrokerEventKind.Rejected:
                    _working.RemoveAll(row => row.BrokerOrderId == brokerEvent.ClientOrderId);
                    _orderSpecs.Remove(brokerEvent.ClientOrderId);
                    PushViolation(new RiskViolation("broker_reject", brokerEvent.Message ?? "Broker rejected the order."));
                    _ = _notify.NotifyAsync(new Notification(
                        "reject",
                        brokerEvent.Message ?? "Broker rejected the order.",
                        brokerEvent.Time,
                        "error"));
                    break;
            }
        }
    }

    private void PushViolation(RiskViolation violation)
    {
        if (_violations.Count >= 20)
        {
            _violations.RemoveAt(0);
        }

        _violations.Add(violation);
    }

    private void ApplyFill(OrderAction action, double price, int quantity)
    {
        var side = action is OrderAction.Buy or OrderAction.BuyToCover ? PositionSide.Long : PositionSide.Short;
        if (_theoretical.IsFlat)
        {
            _theoretical = new Position(side, quantity, price);
            return;
        }

        if (_theoretical.Side == side)
        {
            var totalQty = _theoretical.Quantity + quantity;
            var avg = (_theoretical.AveragePrice * _theoretical.Quantity + price * quantity) / totalQty;
            _theoretical = new Position(side, totalQty, avg);
            return;
        }

        if (quantity >= _theoretical.Quantity)
        {
            var points = _theoretical.Side switch
            {
                PositionSide.Long => price - _theoretical.AveragePrice,
                PositionSide.Short => _theoretical.AveragePrice - price,
                _ => 0d,
            };
            _dailyProfit += points * _instrument.PointValue * _theoretical.Quantity;
            var remainder = quantity - _theoretical.Quantity;
            _theoretical = remainder > 0
                ? new Position(side, remainder, price)
                : Position.Flat;
        }
        else
        {
            var points = _theoretical.Side switch
            {
                PositionSide.Long => price - _theoretical.AveragePrice,
                PositionSide.Short => _theoretical.AveragePrice - price,
                _ => 0d,
            };
            _dailyProfit += points * _instrument.PointValue * quantity;
            _theoretical = new Position(_theoretical.Side, _theoretical.Quantity - quantity, _theoretical.AveragePrice);
        }
    }

    private LiveTradingSnapshot BuildSnapshot()
    {
        PositionReconciliation? recon = null;
        if (_broker is not null)
        {
            recon = _sync.Reconcile(_theoretical, _broker);
        }

        return new LiveTradingSnapshot(
            _armed,
            _arm?.Symbol,
            _arm?.Session ?? BrokerSession.Day,
            _arm?.DefaultTimeInForce ?? TimeInForce.Rod,
            _theoretical,
            _broker,
            recon,
            _working.ToArray(),
            _violations.ToArray(),
            _dailyProfit,
            _fubon.IsLinked);
    }
}