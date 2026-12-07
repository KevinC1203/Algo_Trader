using AlgoTrader.Application.Abstractions;
using AlgoTrader.Application.Execution;
using AlgoTrader.Domain.Market;
using AlgoTrader.Domain.Trading;
using AlgoTrader.Infrastructure.Execution;
using AlgoTrader.Infrastructure.FubonNeo;
using AlgoTrader.Infrastructure.Market;
using AlgoTrader.Infrastructure.PowerLanguage;
using AlgoTrader.Infrastructure.SampleData;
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

    [Fact]
    public async Task Cross_close_opens_and_closes_without_a_duplicate_working_entry()
    {
        var sample = SampleTickReplay.TaiwanIndexDay("TX", 60);
        var runner = Runner();
        var snapshot = await runner.StartAsync(new TickLiveStart(
            "cross",
            "TX",
            TickRunMode.Paper,
            TickTrigger.Tick,
            false,
            null,
            sample.Warmup,
            sample.Ticks,
            StudySource: """
                if close cross over close[1] then
                    buy("Go") 1 contracts next bar at market;
                if marketposition = 1 and close < open then
                    sell("Out") 1 contracts this bar on close;
                """));
        Assert.Contains(snapshot.Fills, fill => fill.Signal == "Go" && fill.Action == nameof(OrderAction.Buy));
        Assert.Contains(snapshot.Fills, fill => fill.Signal == "Out" && fill.Action == nameof(OrderAction.Sell));
        Assert.DoesNotContain(snapshot.Working, order => order.Action == nameof(OrderAction.Buy));
    }

    [Fact]
    public async Task Extra_entry_while_long_is_rejected()
    {
        var opened = await HoldOne();
        Assert.Equal(PositionSide.Long, opened.Runner.Snapshot.Theoretical.Side);
        var before = opened.Runner.Snapshot.OrdersRejected;
        var tick = new Tick(new DateTimeOffset(2024, 10, 29, 11, 0, 0, TimeSpan.FromHours(8)), "TX", 112, 1);
        opened.Runner.RouteForTest(new DesiredOrder("Go", OrderAction.Buy, OrderType.Market, OrderTiming.NextBar, 1, null), tick);
        Assert.Equal(before + 1, opened.Runner.Snapshot.OrdersRejected);
        Assert.DoesNotContain(opened.Runner.Snapshot.Working, order => order.Signal == "Go");
        Assert.Contains(opened.Audit.Recent(10), entry => entry.Detail == "max_entries");
    }

    [Fact]
    public void Sample_day_swings_through_rsi_extremes()
    {
        var closes = SampleMarketLibrary.BuildTaiwanIndexOneMinute(new DateOnly(2024, 10, 29)).Select(bar => bar.Close).ToArray();
        var rsi = WilderRsi(closes, 14);
        Assert.Contains(rsi, value => value < 30);
        Assert.Contains(rsi, value => value > 70);
    }

    [Fact]
    public async Task Paper_replay_fills_one_entry_and_a_this_bar_on_close_exit()
    {
        var runner = Runner();
        var start = new DateTimeOffset(2024, 10, 29, 8, 46, 0, TimeSpan.FromHours(8));
        var warmup = Enumerable.Range(0, 55).Select(i => new Bar(start.AddMinutes(i), 100, 100, 100, 100, 1)).ToArray();
        var ticks = new List<Tick>
        {
            new(new DateTimeOffset(2024, 10, 29, 10, 0, 10, TimeSpan.FromHours(8)), "TX", 100, 1),
            new(new DateTimeOffset(2024, 10, 29, 10, 0, 30, TimeSpan.FromHours(8)), "TX", 112, 1),
            new(new DateTimeOffset(2024, 10, 29, 10, 0, 50, TimeSpan.FromHours(8)), "TX", 112, 1),
            new(new DateTimeOffset(2024, 10, 29, 10, 1, 10, TimeSpan.FromHours(8)), "TX", 112, 1),
            new(new DateTimeOffset(2024, 10, 29, 10, 1, 30, TimeSpan.FromHours(8)), "TX", 112, 1),
            new(new DateTimeOffset(2024, 10, 29, 10, 1, 50, TimeSpan.FromHours(8)), "TX", 105, 1),
            new(new DateTimeOffset(2024, 10, 29, 10, 2, 10, TimeSpan.FromHours(8)), "TX", 100, 1),
            new(new DateTimeOffset(2024, 10, 29, 10, 2, 30, TimeSpan.FromHours(8)), "TX", 100, 1),
        };
        const string study = """
            if marketposition = 0 and close >= 110 then buy("LE") 1 contracts next bar at market;
            if marketposition = 1 then sell("Out") 1 contracts this bar on close;
            """;
        var snapshot = await runner.StartAsync(new TickLiveStart(
            "once",
            "TX",
            TickRunMode.Paper,
            TickTrigger.Tick,
            false,
            null,
            warmup,
            ticks,
            StudySource: study));
        Assert.True(snapshot.TicksSeen > 0);
        Assert.Equal(0, snapshot.OutOfHoursTicks);
        Assert.Equal(PositionSide.Flat, snapshot.Theoretical.Side);
        Assert.Equal(2, snapshot.OrdersSent);
        Assert.Contains(snapshot.Fills, fill => fill.Action == nameof(OrderAction.Buy));
        Assert.Contains(snapshot.Fills, fill => fill.Action == nameof(OrderAction.Sell));
    }

    [Fact]
    public async Task Paper_replay_does_not_repeat_an_entry_while_the_position_is_open()
    {
        var runner = Runner();
        var start = new DateTimeOffset(2024, 10, 29, 8, 46, 0, TimeSpan.FromHours(8));
        var warmup = Enumerable.Range(0, 55).Select(i => new Bar(start.AddMinutes(i), 100, 100, 100, 100, 1)).ToArray();
        var ticks = new List<Tick>();
        var cursor = new DateTimeOffset(2024, 10, 29, 10, 0, 10, TimeSpan.FromHours(8));
        for (var bar = 0; bar < 4; bar++)
        {
            ticks.Add(new Tick(cursor, "TX", 112, 1));
            ticks.Add(new Tick(cursor.AddSeconds(20), "TX", 112, 1));
            ticks.Add(new Tick(cursor.AddSeconds(40), "TX", 112, 1));
            cursor = cursor.AddMinutes(1);
        }

        var snapshot = await runner.StartAsync(new TickLiveStart(
            "hold",
            "TX",
            TickRunMode.Paper,
            TickTrigger.Tick,
            false,
            null,
            warmup,
            ticks,
            StudySource: "if marketposition = 0 and close >= 110 then buy(\"LE\") 1 contracts next bar at market;"));
        Assert.Equal(PositionSide.Long, snapshot.Theoretical.Side);
        Assert.Equal(1, snapshot.Theoretical.Quantity);
        Assert.Equal(1, snapshot.OrdersSent);
    }

    [Fact]
    public async Task Out_of_hours_ticks_are_counted_apart_from_ticks_seen_and_aggregated()
    {
        var runner = Runner();
        var early = new DateTimeOffset(2024, 10, 29, 7, 0, 0, TimeSpan.FromHours(8));
        var ticks = Enumerable.Range(0, 3).Select(i => new Tick(early.AddSeconds(i), "TX", 100, 1)).ToArray();
        var audit = new LiveAuditLog();
        var options = Options.Create(new LiveTradingOptions { Enabled = false, Environment = "Test", EnforceTradingHours = true });
        var watched = new TickLiveRunner(
            new ReplayMarketDataFeed(),
            new AlgoTrader.Infrastructure.SampleData.SampleStrategyCatalog(
                new AlgoTrader.Application.Backtesting.BacktestEngine(new AlgoTrader.Application.Market.MultiDataSynchronizer()),
                new AlgoTrader.Infrastructure.SampleData.SampleMarketLibrary(),
                []),
            new Pl2csPowerLanguageCompiler(),
            new PreTradeRiskGuard(),
            new LiveTradingGate(options.Value),
            audit,
            new FubonVenue(new RecordingGateway(), new LiveTradingGate(options.Value), new LiveAuditLog()),
            options);
        var snapshot = await watched.StartAsync(new TickLiveStart("hours", "TX", TickRunMode.Paper, TickTrigger.Tick, false, null, null, ticks, StudySource: "vars: x(0);"));
        Assert.Equal(0, snapshot.TicksSeen);
        Assert.Equal(3, snapshot.OutOfHoursTicks);
        Assert.Equal(1, audit.Recent(20).Count(entry => entry.Detail.Contains("outside Taiwan futures hours", StringComparison.Ordinal)));
        await watched.StopAsync();
        Assert.Contains(audit.Recent(20), entry => entry.Detail.Contains("x3", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Refused_live_start_leaves_a_running_paper_session_alone()
    {
        var runner = Runner();
        var tick = new Tick(new DateTimeOffset(2024, 10, 29, 9, 0, 1, TimeSpan.FromHours(8)), "TX", 100, 1);
        var paper = await runner.StartAsync(new TickLiveStart("paper", "TX", TickRunMode.Paper, TickTrigger.Tick, false, null, null, [tick], StudySource: "vars: x(0);"));
        Assert.True(paper.Running);
        Assert.Equal(1, paper.TicksSeen);
        var refused = await runner.StartAsync(new TickLiveStart("paper", "TX", TickRunMode.Live, TickTrigger.Tick, false, null, null));
        Assert.False(refused.Running);
        Assert.Contains("Enabled", refused.Detail, StringComparison.Ordinal);
        var still = runner.Snapshot;
        Assert.True(still.Running);
        Assert.Equal("Paper", still.Mode);
        Assert.Equal(1, still.TicksSeen);
    }

    [Fact]
    public async Task Kill_flattens_a_paper_position_and_can_leave_it_open()
    {
        var opened = await HoldOne();
        Assert.Equal(PositionSide.Long, opened.Runner.Snapshot.Theoretical.Side);
        var flat = await opened.Runner.KillAsync();
        Assert.True(flat.Killed);
        Assert.Equal(PositionSide.Flat, flat.Theoretical.Side);
        Assert.Contains(opened.Audit.Recent(50), entry => entry.Kind == "flatten");

        var kept = await HoldOne(flatten: false);
        var stillLong = await kept.Runner.KillAsync();
        Assert.Equal(PositionSide.Long, stillLong.Theoretical.Side);
        Assert.DoesNotContain(kept.Audit.Recent(50), entry => entry.Kind == "flatten");
    }

    [Fact]
    public void Rate_window_resets_and_reconcile_is_quiet_when_flat()
    {
        var guard = new PreTradeRiskGuard();
        guard.Configure(new PreTradeRiskLimits(MaxOrdersPerMinute: 1));
        var now = new DateTimeOffset(2024, 10, 29, 9, 0, 0, TimeSpan.FromHours(8));
        var order = new DesiredOrder("T", OrderAction.Buy, OrderType.Market, OrderTiming.NextBar, 1, null);
        var context = new RiskCheckContext(Position.Flat, 0, 100, 1);
        guard.RecordSubmit(now);
        Assert.Contains(guard.ValidateSubmit(order, context, now), item => item.Code == "rate_limit");
        guard.ResetRateWindow();
        Assert.DoesNotContain(guard.ValidateSubmit(order, context, now), item => item.Code == "rate_limit");

        var audit = new LiveAuditLog(capacity: 5);
        var venue = new FubonVenue(new RecordingGateway(), new LiveTradingGate(new LiveTradingOptions()), audit);
        Assert.Equal("None", venue.Reconcile());
        Assert.Equal("None", venue.Reconcile());
        Assert.DoesNotContain(audit.Recent(10), entry => entry.Kind == "reconcile");
        venue.Arm(false, "", "TX");
        venue.ApplyIntents(
            [new OrderIntent(IntentChange.Submit, null, order)],
            now,
            1);
        Assert.Equal("Review", venue.Reconcile());
        Assert.Equal("Review", venue.Reconcile());
        Assert.Equal(1, audit.Recent(10).Count(entry => entry.Kind == "reconcile"));
    }

    [Fact]
    public void Audit_keeps_the_configured_capacity_and_writes_a_file()
    {
        var path = Path.Combine(Path.GetTempPath(), "algotrader-audit-" + Guid.NewGuid().ToString("N") + ".log");
        var audit = new LiveAuditLog(3, path);
        audit.Append("a", "1");
        audit.Append("a", "2");
        audit.Append("a", "3");
        audit.Append("a", "4");
        var recent = audit.Recent(10);
        Assert.Equal(3, recent.Count);
        Assert.DoesNotContain(recent, entry => entry.Detail == "1");
        Assert.Contains("\"4\"", File.ReadAllText(path), StringComparison.Ordinal);
    }

    [Fact]
    public void Csv_ticks_and_pine_intent_mapping_keep_action_and_quantity()
    {
        var parsed = TickCsvReader.Parse("""
            time,price,size
            2024-10-29T09:00:01+08:00,23010,2
            2024-10-29 09:00:02,23011,1,23010,23012
            """, "TX");
        Assert.Equal(2, parsed.Count);
        Assert.Equal(TimeSpan.FromHours(8), parsed[1].Timestamp.Offset);
        Assert.Equal(23011, parsed[1].Price);
        Assert.Equal(23010, parsed[1].Bid);

        var orders = PineTickBridge.MapLine(
            """{"op":"intents","intents":[{"kind":"order","action":"Sell","qty":"2","orderName":"Out","orderType":"Market","timing":"ThisBarClose","replacesIntentId":""},{"kind":"order","action":"Buy","qty":"1","orderName":"LE","replacesIntentId":"old"}]}""",
            out var error);
        Assert.Null(error);
        var sell = Assert.Single(orders);
        Assert.Equal(OrderAction.Sell, sell.Action);
        Assert.Equal(2, sell.Quantity);
        Assert.Equal(OrderTiming.ThisBarOnClose, sell.Timing);
        var failed = PineTickBridge.MapLine("""{"op":"error","detail":"NaN RSI"}""", out error);
        Assert.Empty(failed);
        Assert.Equal("NaN RSI", error);
    }

    [Fact]
    public async Task Sample_replay_and_csv_replay_reach_the_runner()
    {
        var sample = SampleTickReplay.TaiwanIndexDay("TX", 60);
        Assert.Equal(60, sample.Warmup.Count);
        Assert.NotEmpty(sample.Ticks);
        Assert.Equal(TimeSpan.FromHours(8), sample.Ticks[0].Timestamp.Offset);
        var runner = Runner();
        var csv = string.Join('\n', sample.Ticks.Take(5).Select(tick => $"{tick.Timestamp:O},{tick.Price},1"));
        var snapshot = await runner.StartAsync(new TickLiveStart(
            "csv",
            "TX",
            TickRunMode.Paper,
            TickTrigger.Tick,
            false,
            null,
            sample.Warmup,
            TickCsvReader.Parse(csv, "TX"),
            StudySource: "vars: x(0);"));
        Assert.Equal(5, snapshot.TicksSeen);
        Assert.Contains("replay complete", snapshot.Detail, StringComparison.Ordinal);
    }

    private static async Task<(TickLiveRunner Runner, LiveAuditLog Audit)> HoldOne(bool flatten = true)
    {
        var start = new DateTimeOffset(2024, 10, 29, 8, 46, 0, TimeSpan.FromHours(8));
        var warmup = Enumerable.Range(0, 55).Select(i => new Bar(start.AddMinutes(i), 100, 100, 100, 100, 1)).ToArray();
        var ticks = new List<Tick>();
        var cursor = new DateTimeOffset(2024, 10, 29, 10, 0, 10, TimeSpan.FromHours(8));
        for (var bar = 0; bar < 3; bar++)
        {
            ticks.Add(new Tick(cursor, "TX", 112, 1));
            ticks.Add(new Tick(cursor.AddSeconds(20), "TX", 112, 1));
            cursor = cursor.AddMinutes(1);
        }

        var audit = new LiveAuditLog();
        var options = Options.Create(new LiveTradingOptions { Enabled = false, Environment = "Test", EnforceTradingHours = true });
        var runner = new TickLiveRunner(
            new ReplayMarketDataFeed(),
            new AlgoTrader.Infrastructure.SampleData.SampleStrategyCatalog(
                new AlgoTrader.Application.Backtesting.BacktestEngine(new AlgoTrader.Application.Market.MultiDataSynchronizer()),
                new AlgoTrader.Infrastructure.SampleData.SampleMarketLibrary(),
                []),
            new Pl2csPowerLanguageCompiler(),
            new PreTradeRiskGuard(),
            new LiveTradingGate(options.Value),
            audit,
            new FubonVenue(new RecordingGateway(), new LiveTradingGate(options.Value), new LiveAuditLog()),
            options);
        await runner.StartAsync(new TickLiveStart(
            "hold",
            "TX",
            TickRunMode.Paper,
            TickTrigger.Tick,
            false,
            null,
            warmup,
            ticks,
            FlattenOnKill: flatten,
            StudySource: "if marketposition = 0 and close >= 110 then buy(\"LE\") 1 contracts next bar at market;"));
        return (runner, audit);
    }

    [Fact]
    public async Task Pine_rsi_strategy_places_paper_orders_after_default_warmup()
    {
        var source = await File.ReadAllTextAsync(FindRsiStrategy());
        var sample = SampleTickReplay.TaiwanIndexDay("TX");
        Assert.Equal(60, sample.Warmup.Count);
        var runner = Runner();
        try
        {
            var snapshot = await runner.StartAsync(new TickLiveStart(
                "rsi-strategy",
                "TX",
                TickRunMode.Paper,
                TickTrigger.Tick,
                false,
                source,
                sample.Warmup,
                sample.Ticks));
            Assert.True(snapshot.Running, snapshot.Detail);
            Assert.True(snapshot.OrdersSent > 0, snapshot.Detail);
        }
        finally
        {
            await runner.StopAsync();
        }
    }

    [Fact]
    public async Task Missing_study_does_not_start_a_stub()
    {
        var runner = Runner();
        var snapshot = await runner.StartAsync(new TickLiveStart("missing", "TX", TickRunMode.Paper, TickTrigger.Tick, false, null, null));
        Assert.False(snapshot.Running);
        Assert.Contains("Pine", snapshot.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Pine_strategy_id_uses_the_bridge_without_a_request_source()
    {
        var script = Path.Combine(Path.GetTempPath(), "pine-bridge-" + Guid.NewGuid().ToString("N") + ".py");
        await File.WriteAllTextAsync(script, """
            import json, sys
            armed = False
            for raw in sys.stdin:
                line = raw.strip()
                if not line:
                    continue
                msg = json.loads(line)
                op = msg.get("op")
                if op == "init":
                    if "rsi up" not in (msg.get("source") or ""):
                        print(json.dumps({"op": "error", "detail": "missing pine source"}), flush=True)
                    else:
                        print(json.dumps({"op": "ready"}), flush=True)
                elif op == "tick":
                    price = float(msg.get("price") or 0)
                    intents = []
                    if (not armed) and price >= 110:
                        intents = [{"kind": "order", "action": "Buy", "qty": "1", "orderName": "Long", "orderType": "Market", "timing": "NextBar", "replacesIntentId": ""}]
                        armed = True
                    elif armed and price <= 90:
                        intents = [{"kind": "order", "action": "Sell", "qty": "1", "orderName": "XL", "orderType": "Market", "timing": "ThisBarClose", "replacesIntentId": ""}]
                        armed = False
                    print(json.dumps({"op": "intents", "intents": intents}), flush=True)
                elif op == "fill":
                    print(json.dumps({"op": "ok"}), flush=True)
                elif op == "stop":
                    print(json.dumps({"op": "bye"}), flush=True)
                    break
                else:
                    print(json.dumps({"op": "ok"}), flush=True)
            """);
        var previous = Environment.GetEnvironmentVariable("ALGOTRADER_PINE_BRIDGE");
        Environment.SetEnvironmentVariable("ALGOTRADER_PINE_BRIDGE", script);
        try
        {
            var catalog = new SampleStrategyCatalog(
                new AlgoTrader.Application.Backtesting.BacktestEngine(new AlgoTrader.Application.Market.MultiDataSynchronizer()),
                new SampleMarketLibrary(),
                []);
            catalog.RememberPineSource("rsi-mean", "//@version=6\nrsi up\n");
            var options = Options.Create(new LiveTradingOptions { Enabled = false, Environment = "Test", EnforceTradingHours = true });
            var runner = new TickLiveRunner(
                new ReplayMarketDataFeed(),
                catalog,
                new Pl2csPowerLanguageCompiler(),
                new PreTradeRiskGuard(),
                new LiveTradingGate(options.Value),
                new LiveAuditLog(),
                new FubonVenue(new RecordingGateway(), new LiveTradingGate(options.Value), new LiveAuditLog()),
                options);
            var start = new DateTimeOffset(2024, 10, 29, 9, 0, 10, TimeSpan.FromHours(8));
            Tick At(int minute, int second, double price) => new(start.AddMinutes(minute).AddSeconds(second - 10), "TX", price, 1);
            var snapshot = await runner.StartAsync(new TickLiveStart(
                "rsi-mean",
                "TX",
                TickRunMode.Paper,
                TickTrigger.Tick,
                false,
                null,
                null,
                [At(0, 10, 100), At(0, 40, 112), At(1, 10, 112), At(1, 40, 90), At(2, 10, 90)]));
            Assert.Contains("pine", snapshot.Detail, StringComparison.OrdinalIgnoreCase);
            Assert.Contains(snapshot.Fills, fill => fill.Signal == "Long" && fill.Action == nameof(OrderAction.Buy));
            Assert.Contains(snapshot.Fills, fill => fill.Signal == "XL" && fill.Action == nameof(OrderAction.Sell));
            Assert.Equal(PositionSide.Flat, snapshot.Theoretical.Side);
        }
        finally
        {
            Environment.SetEnvironmentVariable("ALGOTRADER_PINE_BRIDGE", previous);
            try { File.Delete(script); } catch (IOException) { }
        }
    }

    private static List<double> WilderRsi(IReadOnlyList<double> closes, int length)
    {
        var values = new List<double>();
        if (closes.Count <= length)
        {
            return values;
        }

        double gain = 0;
        double loss = 0;
        for (var i = 1; i <= length; i++)
        {
            var change = closes[i] - closes[i - 1];
            if (change >= 0)
            {
                gain += change;
            }
            else
            {
                loss -= change;
            }
        }

        gain /= length;
        loss /= length;
        values.Add(loss == 0 ? 100 : 100 - (100 / (1 + (gain / loss))));
        for (var i = length + 1; i < closes.Count; i++)
        {
            var change = closes[i] - closes[i - 1];
            gain = ((gain * (length - 1)) + Math.Max(change, 0)) / length;
            loss = ((loss * (length - 1)) + Math.Max(-change, 0)) / length;
            values.Add(loss == 0 ? 100 : 100 - (100 / (1 + (gain / loss))));
        }

        return values;
    }

    private static string FindRsiStrategy()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            var path = Path.Combine(dir.FullName, "external", "pine2py", "examples", "rsi_strategy.pine");
            if (File.Exists(path))
            {
                return path;
            }

            dir = dir.Parent;
        }

        throw new FileNotFoundException("rsi_strategy.pine");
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

        public FubonTradeOutcome PlaceFuturesOrder(BrokerOrderRequest request, string account) => new(false, false, null, "test");

        public FubonTradeOutcome CancelFuturesOrder(string brokerOrderId, string account) => new(false, false, brokerOrderId, "test");

        public FubonMarketSubscribeOutcome SubscribeFutureTrades(string symbol, bool afterHours) => new(false, "test");

        public event Action<Tick>? TradeReceived { add { } remove { } }

        public event Action<FubonBrokerNotice>? BrokerNoticeReceived { add { } remove { } }
    }
}
