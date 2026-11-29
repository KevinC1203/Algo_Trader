using AlgoTrader.Application.Abstractions;
using AlgoTrader.Application.Execution;
using AlgoTrader.Application.Notifications;
using AlgoTrader.Domain.Trading;
using AlgoTrader.Infrastructure.Execution;
using AlgoTrader.Infrastructure.FubonNeo;
using AlgoTrader.Infrastructure.Notifications;
using Microsoft.AspNetCore.Mvc.Testing;
using System.Net.Http.Json;

namespace AlgoTrader.Tests;

public class Phase3LiveTests
{
    [Fact]
    public void Fubon_mapper_maps_day_session_and_rod()
    {
        var desired = new DesiredOrder("LE", OrderAction.Buy, OrderType.Limit, OrderTiming.NextBar, 2, 23_100);
        var mapped = FubonOrderMapper.Map(desired, "TXFF4", BrokerSession.Day, TimeInForce.Rod, "AT-1");
        Assert.Equal("TXFF4", mapped.Symbol);
        Assert.Equal(BrokerSession.Day, mapped.Session);
        Assert.Equal(TimeInForce.Rod, mapped.TimeInForce);
        Assert.Equal(23_100d, mapped.LimitPrice);
        Assert.Equal("ROD", FubonOrderMapper.DescribeTimeInForce(mapped.TimeInForce));
    }

    [Fact]
    public void Risk_guard_blocks_oversized_and_fat_finger_orders()
    {
        var guard = new PreTradeRiskGuard();
        guard.Configure(new PreTradeRiskLimits(MaxOrderQuantity: 2, FatFingerTicks: 5));
        var now = DateTimeOffset.UtcNow;
        var context = new RiskCheckContext(Position.Flat, 0, 23_000, 1);
        var big = new DesiredOrder("LE", OrderAction.Buy, OrderType.Limit, OrderTiming.NextBar, 5, 23_000);
        var fat = new DesiredOrder("LE", OrderAction.Buy, OrderType.Limit, OrderTiming.NextBar, 1, 23_050);
        Assert.Contains(guard.ValidateSubmit(big, context, now), violation => violation.Code == "max_order_qty");
        Assert.Contains(guard.ValidateSubmit(fat, context, now), violation => violation.Code == "fat_finger");
    }

    [Fact]
    public async Task Live_coordinator_reconciles_submit_amend_and_cancel()
    {
        var harness = CreateHarness();
        await harness.Coordinator.ArmAsync(new LiveTradingArmRequest(
            "TXFF4",
            BrokerSession.Day,
            TimeInForce.Rod,
            new PreTradeRiskLimits(10, 20, FatFingerTicks: 200)));
        var original = new DesiredOrder("LE", OrderAction.Buy, OrderType.Stop, OrderTiming.NextBar, 1, 23_100);
        await harness.Coordinator.ApplyDesiredAsync([original], 23_100);
        Assert.Single(harness.Coordinator.Snapshot.Working);

        await harness.Coordinator.ApplyDesiredAsync([original with { Price = 23_101 }], 23_000);
        Assert.Equal(23_101d, Assert.Single(harness.Coordinator.Snapshot.Working).Spec.Price);

        await harness.Coordinator.ApplyDesiredAsync([], 23_000);
        Assert.Empty(harness.Coordinator.Snapshot.Working);
        Assert.Empty(harness.Broker.OpenOrders);
    }

    [Fact]
    public async Task Position_drift_triggers_notification()
    {
        var harness = CreateHarness();
        await harness.Coordinator.ArmAsync(new LiveTradingArmRequest("TXFF4", BrokerSession.Day, TimeInForce.Rod, null));
        await harness.Coordinator.RefreshBrokerPositionAsync(new Position(PositionSide.Short, 1, 23_000));
        Assert.False(harness.Coordinator.Snapshot.Reconciliation?.InSync);
        Assert.Contains(harness.Log.History, note => note.Title == "position drift");
    }

    [Fact]
    public void Telegram_formatter_escapes_markdown_tokens()
    {
        var text = TelegramMessageFormatter.Format(new Notification("fill*test", "LE @ 100", DateTimeOffset.Parse("2024-01-01T12:00:00+08:00"), "info"));
        Assert.Contains("\\*", text, StringComparison.Ordinal);
        Assert.Contains("fill\\*test", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Live_api_exposes_status_and_blocks_read_only_posts()
    {
        await using var factory = new WebApplicationFactory<Program>();
        var client = factory.CreateClient();
        var status = await client.GetFromJsonAsync<LiveStatusRow>("/api/live/status");
        Assert.NotNull(status);
        Assert.False(status.Armed);

        client.DefaultRequestHeaders.Add("X-AlgoTrader-Access", "read-only");
        var blocked = await client.PostAsJsonAsync("/api/live/arm", new { symbol = "TXFF4", session = "Day", defaultTimeInForce = "Rod" });
        Assert.Equal(System.Net.HttpStatusCode.Forbidden, blocked.StatusCode);
    }

    [Fact]
    public void Fubon_trading_gateway_reports_unlinked_sdk()
    {
        var gateway = new FubonTradingGateway(new FubonSdkGateway());
        var outcome = gateway.PlaceOrder(
            new BrokerOrderRequest("AT-1", "TXFF4", OrderAction.Buy, OrderType.Market, 1, null, null, TimeInForce.Rod, BrokerSession.Day, "LE"),
            "123");
        Assert.False(outcome.Linked);
    }

    private static LiveTestHarness CreateHarness()
    {
        var broker = new InMemoryOrderExecutionService();
        var log = new LoggingNotificationService();
        var telegram = new TelegramNotificationService();
        var notify = new CompositeNotificationService(log, telegram);
        var risk = new PreTradeRiskGuard();
        var session = new FakeFubonSession();
        var gateway = new FubonTradingGateway(new FubonSdkGateway());
        var router = new LiveOrderRouter(broker, risk, gateway, notify);
        var sync = new PositionSynchronizer();
        var coordinator = new LiveTradingCoordinator(router, risk, sync, gateway, session, notify);
        return new LiveTestHarness(broker, log, coordinator);
    }

    private sealed record LiveTestHarness(InMemoryOrderExecutionService Broker, LoggingNotificationService Log, LiveTradingCoordinator Coordinator);

    private sealed class FakeFubonSession : IFubonSession
    {
        public FubonSessionStatus Status { get; private set; } = FubonSessionStatus.LoggedOut with { ActiveAccount = "000" };

        public Task<FubonSessionStatus> LoginAsync(FubonLoginCredentials credentials, bool remember, bool useRememberedSecrets, CancellationToken cancellationToken = default) =>
            Task.FromResult(Status);

        public Task<FubonSessionStatus> LogoutAsync(bool forgetSecrets, CancellationToken cancellationToken = default) =>
            Task.FromResult(Status);

        public Task<FubonSessionStatus> ReconnectAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(Status);

        public Task<FubonSessionStatus> SelectAccountAsync(string account, CancellationToken cancellationToken = default) =>
            Task.FromResult(Status);
    }

    private sealed record LiveStatusRow(bool Armed, bool FubonLinked);
}