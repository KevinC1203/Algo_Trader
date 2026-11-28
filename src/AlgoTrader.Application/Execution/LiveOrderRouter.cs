using AlgoTrader.Application.Abstractions;
using AlgoTrader.Domain.Trading;

namespace AlgoTrader.Application.Execution;

/// <summary>
/// Applies reconciled intents to <see cref="IOrderExecutionService"/>, mapping each
/// desired row through <see cref="FubonOrderMapper"/> and pre-trade risk checks.
/// </summary>
public sealed class LiveOrderRouter
{
    private readonly IOrderExecutionService _broker;
    private readonly PreTradeRiskGuard _risk;
    private readonly IFubonTradingClient _fubon;
    private readonly INotificationService _notify;

    public LiveOrderRouter(
        IOrderExecutionService broker,
        PreTradeRiskGuard risk,
        IFubonTradingClient fubon,
        INotificationService notify)
    {
        _broker = broker;
        _risk = risk;
        _fubon = fubon;
        _notify = notify;
    }

    public async Task<LiveApplyResult> ApplyAsync(
        IReadOnlyList<OrderIntent> intents,
        IReadOnlyList<LiveWorkingOrder> working,
        LiveTradingArmRequest arm,
        RiskCheckContext context,
        string? activeAccount,
        int nextWorkingId,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(intents);
        var violations = new List<RiskViolation>();
        var submitted = new List<LiveWorkingOrder>();
        var amended = new List<(int WorkingId, DesiredOrder Spec)>();
        var cancelled = new List<int>();
        var workingId = nextWorkingId;
        foreach (var intent in intents)
        {
            switch (intent.Change)
            {
                case IntentChange.Submit:
                    var submit = await SubmitAsync(intent.Order, arm, context, activeAccount, workingId, now, cancellationToken).ConfigureAwait(false);
                    violations.AddRange(submit.Violations);
                    if (submit.Row is not null)
                    {
                        submitted.Add(submit.Row);
                        workingId++;
                    }

                    break;
                case IntentChange.Amend:
                    var amendViolations = await AmendAsync(intent, working, arm, context, activeAccount, now, cancellationToken).ConfigureAwait(false);
                    violations.AddRange(amendViolations);
                    if (amendViolations.Count == 0 && intent.WorkingId is int amendId)
                    {
                        amended.Add((amendId, intent.Order));
                    }

                    break;
                case IntentChange.Cancel:
                    if (intent.WorkingId is int cancelId)
                    {
                        await CancelAsync(intent, working, activeAccount, cancellationToken).ConfigureAwait(false);
                        cancelled.Add(cancelId);
                    }

                    break;
            }
        }

        return new LiveApplyResult(violations, submitted, amended, cancelled);
    }

    private async Task<(IReadOnlyList<RiskViolation> Violations, LiveWorkingOrder? Row)> SubmitAsync(
        DesiredOrder desired,
        LiveTradingArmRequest arm,
        RiskCheckContext context,
        string? activeAccount,
        int workingId,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var checks = _risk.ValidateSubmit(desired, context, now);
        if (checks.Count > 0)
        {
            foreach (var violation in checks)
            {
                await _notify.NotifyAsync(new Notification("risk", violation.Message, now, "warn"), cancellationToken).ConfigureAwait(false);
            }

            return (checks, null);
        }

        _risk.RecordSubmit(now);
        var clientId = $"AT-{workingId}";
        var mapped = FubonOrderMapper.Map(desired, arm.Symbol, arm.Session, arm.DefaultTimeInForce, clientId);
        if (_fubon.IsLinked && !string.IsNullOrWhiteSpace(activeAccount))
        {
            var outcome = _fubon.PlaceOrder(mapped, activeAccount);
            if (!outcome.Success)
            {
                await _notify.NotifyAsync(new Notification("reject", outcome.Message ?? "Broker rejected the order.", now, "error"), cancellationToken).ConfigureAwait(false);
                return ([new RiskViolation("broker_reject", outcome.Message ?? "Broker rejected the order.")], null);
            }
        }

        var domain = new Order(
            clientId,
            desired.SignalName,
            desired.Action,
            desired.Type,
            desired.Timing,
            desired.Quantity,
            desired.Price,
            0,
            now);
        await _broker.SubmitAsync(domain, cancellationToken).ConfigureAwait(false);
        await _notify.NotifyAsync(new Notification("order", $"{desired.SignalName} {desired.Action} {desired.Quantity}", now, "info"), cancellationToken).ConfigureAwait(false);
        return ([], new LiveWorkingOrder(workingId, clientId, desired));
    }

    private async Task<IReadOnlyList<RiskViolation>> AmendAsync(
        OrderIntent intent,
        IReadOnlyList<LiveWorkingOrder> working,
        LiveTradingArmRequest arm,
        RiskCheckContext context,
        string? activeAccount,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var checks = _risk.ValidateSubmit(intent.Order, context, now);
        if (checks.Count > 0)
        {
            return checks;
        }

        var row = working.FirstOrDefault(item => item.WorkingId == intent.WorkingId);
        if (row is null)
        {
            return [new RiskViolation("missing_working", $"Working id {intent.WorkingId} was not found.")];
        }

        _risk.RecordSubmit(now);
        var mapped = FubonOrderMapper.Map(intent.Order, arm.Symbol, arm.Session, arm.DefaultTimeInForce, row.BrokerOrderId);
        if (_fubon.IsLinked && !string.IsNullOrWhiteSpace(activeAccount))
        {
            _fubon.AmendOrder(row.BrokerOrderId, mapped, activeAccount);
        }

        var domain = new Order(
            row.BrokerOrderId,
            intent.Order.SignalName,
            intent.Order.Action,
            intent.Order.Type,
            intent.Order.Timing,
            intent.Order.Quantity,
            intent.Order.Price,
            0,
            now);
        await _broker.AmendAsync(row.BrokerOrderId, domain, cancellationToken).ConfigureAwait(false);
        return [];
    }

    private async Task CancelAsync(
        OrderIntent intent,
        IReadOnlyList<LiveWorkingOrder> working,
        string? activeAccount,
        CancellationToken cancellationToken)
    {
        var row = working.FirstOrDefault(item => item.WorkingId == intent.WorkingId);
        if (row is null)
        {
            return;
        }

        if (_fubon.IsLinked && !string.IsNullOrWhiteSpace(activeAccount))
        {
            _fubon.CancelOrder(row.BrokerOrderId, activeAccount);
        }

        await _broker.CancelAsync(row.BrokerOrderId, cancellationToken).ConfigureAwait(false);
    }
}