using AlgoTrader.Application.Abstractions;
using AlgoTrader.Application.Execution;
using AlgoTrader.Domain.Market;
using AlgoTrader.Domain.Trading;
using AlgoTrader.Infrastructure.Execution;
using AlgoTrader.Infrastructure.FubonNeo;
using AlgoTrader.Infrastructure.Market;
using AlgoTrader.Infrastructure.PowerLanguage;
using Microsoft.Extensions.Options;

namespace AlgoTrader.Tests;

public class TickLiveTests
{
    [Fact]
    public async Task Replay_feed_marks_a_serial_gap()
    {
        var feed = new ReplayMarketDataFeed();
        var seen = new List<Tick>();
        feed.TickReceived += seen.Add;
        var start = new DateTimeOffset(2024, 10, 29, 9, 0, 0, TimeSpan.FromHours(8));
        await feed.StartAsync(new MarketFeedRequest("TX", true,
        [
            new Tick(start, "TX", 100, 1, 99, 101, 1),
            new Tick(start.AddSeconds(1), "TX", 101, 1, 100, 102, 4),
        ]));
        Assert.Equal(2, seen.Count);
        Assert.Equal(MarketFeedHealth.Gap, feed.Status.Health);
        Assert.Equal("Asia/Taipei", TimeZoneInfo.FindSystemTimeZoneById("Asia/Taipei").Id);
        Assert.Equal(TimeSpan.FromHours(8), seen[0].Timestamp.Offset);
    }

    [Fact]
    public void Risk_rejects_an_oversized_order_and_a_duplicate()
    {
        var runner = Runner();
        var tick = new Tick(new DateTimeOffset(2024, 10, 29, 9, 0, 0, TimeSpan.FromHours(8)), "TX", 20000, 1);
        runner.RouteForTest(new DesiredOrder("Big", OrderAction.Buy, OrderType.Market, OrderTiming.NextBar, 50, null), tick);
        Assert.Equal(1, runner.Snapshot.OrdersRejected);
        runner.RouteForTest(new DesiredOrder("T", OrderAction.Buy, OrderType.Market, OrderTiming.NextBar, 1, null), tick);
        runner.RouteForTest(new DesiredOrder("T", OrderAction.Buy, OrderType.Market, OrderTiming.NextBar, 1, null), tick.Timestamp.AddMilliseconds(10) == tick.Timestamp
            ? tick
            : new Tick(tick.Timestamp, "TX", 20000, 1));
        Assert.Equal(1, runner.Snapshot.OrdersSent);
        Assert.True(runner.Snapshot.OrdersRejected >= 2);
    }

    [Fact]
    public async Task Kill_switch_stops_the_runner_and_live_orders_stay_off_without_confirmation()
    {
        var runner = Runner();
        var blocked = await runner.StartAsync(new TickLiveStart("demo-hold", "TX", TickRunMode.Live, TickTrigger.Tick, false, null, null));
        Assert.False(blocked.Running);
        Assert.Contains("Enabled", blocked.Detail, StringComparison.OrdinalIgnoreCase);
        var confirmed = Options.Create(new LiveTradingOptions { Enabled = true, Environment = "Test" });
        var open = new TickLiveRunner(
            new ReplayMarketDataFeed(),
            new AlgoTrader.Infrastructure.SampleData.SampleStrategyCatalog(
                new AlgoTrader.Application.Backtesting.BacktestEngine(new AlgoTrader.Application.Market.MultiDataSynchronizer()),
                new AlgoTrader.Infrastructure.SampleData.SampleMarketLibrary(),
                []),
            new Pl2csPowerLanguageCompiler(),
            new PreTradeRiskGuard(),
            new LiveTradingGate(confirmed.Value),
            new LiveAuditLog(),
            new FubonVenue(new RecordingGateway(), new LiveTradingGate(confirmed.Value), new LiveAuditLog()),
            confirmed);
        var needsConfirm = await open.StartAsync(new TickLiveStart("demo-hold", "TX", TickRunMode.Live, TickTrigger.Tick, false, null, null));
        Assert.False(needsConfirm.Running);
        Assert.Contains("confirmation", needsConfirm.Detail, StringComparison.OrdinalIgnoreCase);

        await runner.StartAsync(new TickLiveStart("tick-demo", "TX", TickRunMode.Paper, TickTrigger.Tick, false, null, null));
        var killed = await runner.KillAsync();
        Assert.True(killed.Killed);
        Assert.False(killed.Running);
    }

    [Fact]
    public void Fubon_venue_does_not_call_the_gateway_until_the_test_environment_is_confirmed()
    {
        var gateway = new RecordingGateway();
        var audit = new LiveAuditLog();
        var gate = new LiveTradingGate(new LiveTradingOptions { Enabled = false, Environment = "Test" });
        var venue = new FubonVenue(gateway, gate, audit);
        venue.Arm(false, "", "TX");
        venue.ApplyIntents(
        [
            new OrderIntent(IntentChange.Submit, null, new DesiredOrder("T", OrderAction.Buy, OrderType.Market, OrderTiming.NextBar, 1, null)),
        ],
            DateTimeOffset.Now,
            1);
        Assert.Equal(0, gateway.Places);
        Assert.Contains(audit.Recent(), entry => entry.Kind == "reject");

        var open = new LiveTradingGate(new LiveTradingOptions { Enabled = true, Environment = "Test" });
        var live = new FubonVenue(gateway, open, audit);
        live.Arm(true, "test-account", "TX");
        live.ApplyIntents(
        [
            new OrderIntent(IntentChange.Submit, null, new DesiredOrder("T", OrderAction.Buy, OrderType.Limit, OrderTiming.NextBar, 1, 100)),
        ],
            DateTimeOffset.Now,
            1);
        Assert.Equal(1, gateway.Places);
        Assert.Equal("Review", live.Reconcile());
    }

    [Fact]
    public async Task Pl2cs_tick_session_accepts_a_replayed_print()
    {
        var compiler = new Pl2csPowerLanguageCompiler();
        var compiled = await compiler.CompileAsync(new PowerLanguageSource("Tick", "if close > open then buy(\"T\") 1 contracts next bar at market;"));
        var create = compiled.CreateStrategy ?? throw new InvalidOperationException("compile");
        var strategy = Assert.IsType<Pl2csHostedStrategy>(create());
        strategy.ArmTicks(Instrument.TaiwanIndexFutures, TimeSpan.FromHours(8));
        var tick = new Tick(new DateTimeOffset(2024, 10, 29, 9, 1, 0, TimeSpan.FromHours(8)), "TX~", 101, 2, 100, 102, 1);
        var orders = strategy.PushTick(tick);
        Assert.NotNull(orders);
        var reflected = new FubonReflectionTickFeed(new FakeSdk());
        reflected.PublishReflected("TX~", tick.Timestamp, tick.Price, tick.Size, tick.Bid, tick.Ask, 1);
        Assert.Equal(1, reflected.Status.Ticks);
    }

    private static TickLiveRunner Runner()
    {
        var options = Options.Create(new LiveTradingOptions { Enabled = false, Environment = "Test", EnforceTradingHours = true });
        return new TickLiveRunner(
            new ReplayMarketDataFeed(),
            new AlgoTrader.Infrastructure.SampleData.SampleStrategyCatalog(
                new AlgoTrader.Application.Backtesting.BacktestEngine(new AlgoTrader.Application.Market.MultiDataSynchronizer()),
                new AlgoTrader.Infrastructure.SampleData.SampleMarketLibrary(),
                []),
            new Pl2csPowerLanguageCompiler(),
            new PreTradeRiskGuard(),
            new LiveTradingGate(options.Value),
            new LiveAuditLog(),
            new FubonVenue(new RecordingGateway(), new LiveTradingGate(options.Value), new LiveAuditLog()),
            options);
    }

    private sealed class RecordingGateway : IFubonTradingClient
    {
        public int Places { get; private set; }

        public bool IsLinked => true;

        public FubonTradeOutcome PlaceOrder(BrokerOrderRequest request, string account)
        {
            Places++;
            return new FubonTradeOutcome(true, false, request.ClientOrderId, "test gateway does not send");
        }

        public FubonTradeOutcome CancelOrder(string brokerOrderId, string account) => new(true, true, brokerOrderId, "cancel");

        public FubonTradeOutcome AmendOrder(string brokerOrderId, BrokerOrderRequest request, string account) => new(true, false, brokerOrderId, "amend");
    }

    private sealed class FakeSdk : IFubonSdkClient
    {
        public bool IsLinked => false;

        public string? LinkDetail => "test";

        public FubonSdkLoginOutcome Login(FubonLoginCredentials credentials) => new(false, false, "test", []);

        public void Logout()
        {
        }
    }
}
