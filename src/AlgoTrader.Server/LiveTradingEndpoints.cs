using AlgoTrader.Application.Abstractions;
using AlgoTrader.Domain.Trading;
using AlgoTrader.Server.Hubs;
using Microsoft.AspNetCore.SignalR;

namespace AlgoTrader.Server;

public static class LiveTradingEndpoints
{
    public static void Map(IEndpointRouteBuilder app)
    {
        app.MapGet("/api/live/status", (ILiveTradingCoordinator live) => Results.Ok(LiveStatusDto.From(live.Snapshot)));

        app.MapPost("/api/live/arm", async (LiveArmDto body, ILiveTradingCoordinator live, IHubContext<LiveHub> hub) =>
        {
            var snapshot = await live.ArmAsync(body.ToRequest()).ConfigureAwait(false);
            await hub.Clients.All.SendAsync("live", LiveStatusDto.From(snapshot)).ConfigureAwait(false);
            return Results.Ok(LiveStatusDto.From(snapshot));
        });

        app.MapPost("/api/live/disarm", async (ILiveTradingCoordinator live, IHubContext<LiveHub> hub) =>
        {
            var snapshot = await live.DisarmAsync().ConfigureAwait(false);
            await hub.Clients.All.SendAsync("live", LiveStatusDto.From(snapshot)).ConfigureAwait(false);
            return Results.Ok(LiveStatusDto.From(snapshot));
        });

        app.MapPost("/api/live/desired", async (LiveDesiredDto body, ILiveTradingCoordinator live, IHubContext<LiveHub> hub) =>
        {
            var desired = body.Orders.Select(row => row.ToDesired()).ToArray();
            var snapshot = await live.ApplyDesiredAsync(desired, body.ReferencePrice).ConfigureAwait(false);
            await hub.Clients.All.SendAsync("live", LiveStatusDto.From(snapshot)).ConfigureAwait(false);
            return Results.Ok(LiveStatusDto.From(snapshot));
        });

        app.MapPost("/api/live/broker-position", async (LiveBrokerPositionDto body, ILiveTradingCoordinator live, IHubContext<LiveHub> hub) =>
        {
            var position = new Position(body.Side, body.Quantity, body.AveragePrice);
            var snapshot = await live.RefreshBrokerPositionAsync(position).ConfigureAwait(false);
            await hub.Clients.All.SendAsync("live", LiveStatusDto.From(snapshot)).ConfigureAwait(false);
            return Results.Ok(LiveStatusDto.From(snapshot));
        });

        app.MapPost("/api/live/broker-event", (LiveBrokerEventDto body, ILiveTradingCoordinator live, IHubContext<LiveHub> hub) =>
        {
            live.OnBrokerEvent(body.ToEvent());
            var snapshot = live.Snapshot;
            hub.Clients.All.SendAsync("live", LiveStatusDto.From(snapshot));
            return Results.Ok(LiveStatusDto.From(snapshot));
        });
    }

    private sealed record LiveArmDto(
        string Symbol,
        BrokerSession Session,
        TimeInForce DefaultTimeInForce,
        PreTradeRiskLimits? RiskLimits)
    {
        public LiveTradingArmRequest ToRequest() => new(Symbol, Session, DefaultTimeInForce, RiskLimits);
    }

    private sealed record LiveDesiredDto(double ReferencePrice, IReadOnlyList<LiveDesiredOrderDto> Orders);

    private sealed record LiveDesiredOrderDto(
        string SignalName,
        OrderAction Action,
        OrderType Type,
        OrderTiming Timing,
        int Quantity,
        double? Price)
    {
        public DesiredOrder ToDesired() => new(SignalName, Action, Type, Timing, Quantity, Price);
    }

    private sealed record LiveBrokerPositionDto(PositionSide Side, int Quantity, double AveragePrice);

    private sealed record LiveBrokerEventDto(
        BrokerEventKind Kind,
        string ClientOrderId,
        string? BrokerOrderId,
        DateTimeOffset Time,
        double? FillPrice,
        int? FillQuantity,
        string? Message)
    {
        public BrokerExecutionEvent ToEvent() =>
            new(Kind, ClientOrderId, BrokerOrderId, Time, FillPrice, FillQuantity, Message);
    }

    private sealed record LiveStatusDto(
        bool Armed,
        string? Symbol,
        BrokerSession Session,
        TimeInForce DefaultTimeInForce,
        PositionDto Theoretical,
        PositionDto? Broker,
        PositionReconciliationDto? Reconciliation,
        IReadOnlyList<LiveWorkingDto> Working,
        IReadOnlyList<RiskViolation> RecentViolations,
        double DailyProfitCurrency,
        bool FubonLinked)
    {
        public static LiveStatusDto From(LiveTradingSnapshot snapshot) => new(
            snapshot.Armed,
            snapshot.Symbol,
            snapshot.Session,
            snapshot.DefaultTimeInForce,
            PositionDto.From(snapshot.Theoretical),
            snapshot.Broker is null ? null : PositionDto.From(snapshot.Broker),
            snapshot.Reconciliation is null ? null : PositionReconciliationDto.From(snapshot.Reconciliation),
            snapshot.Working.Select(LiveWorkingDto.From).ToArray(),
            snapshot.RecentViolations,
            snapshot.DailyProfitCurrency,
            snapshot.FubonLinked);
    }

    private sealed record PositionDto(PositionSide Side, int Quantity, double AveragePrice, bool IsFlat)
    {
        public static PositionDto From(Position position) =>
            new(position.Side, position.Quantity, position.AveragePrice, position.IsFlat);
    }

    private sealed record PositionReconciliationDto(
        PositionDto Theoretical,
        PositionDto Broker,
        int QuantityDelta,
        bool InSync,
        string Detail)
    {
        public static PositionReconciliationDto From(PositionReconciliation recon) => new(
            PositionDto.From(recon.Theoretical),
            PositionDto.From(recon.Broker),
            recon.QuantityDelta,
            recon.InSync,
            recon.Detail);
    }

    private sealed record LiveWorkingDto(int WorkingId, string BrokerOrderId, LiveDesiredOrderDto Spec)
    {
        public static LiveWorkingDto From(LiveWorkingOrder row) => new(
            row.WorkingId,
            row.BrokerOrderId,
            new LiveDesiredOrderDto(
                row.Spec.SignalName,
                row.Spec.Action,
                row.Spec.Type,
                row.Spec.Timing,
                row.Spec.Quantity,
                row.Spec.Price));
    }
}