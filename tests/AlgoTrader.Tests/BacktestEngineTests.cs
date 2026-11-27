using AlgoTrader.Application.Abstractions;
using AlgoTrader.Domain.Backtest;
using AlgoTrader.Domain.Market;
using AlgoTrader.Domain.Trading;

namespace AlgoTrader.Tests;

public class BacktestEngineTests
{
    [Fact]
    public void SetStopLoss_is_active_only_on_the_bar_that_called_it()
    {
        var report = TestSupport.Run(
            new ScriptStrategy(ctx =>
            {
                switch (ctx.CurrentBarIndex)
                {
                    case 0:
                        ctx.Buy("LE", 1, OrderRequest.NextBarMarket());
                        break;
                    case 1:
                    case 3:
                        ctx.SetStopLoss(1000);
                        break;
                }
            }),
            bars:
            [
                TestSupport.Bar("2024-01-02T09:00:00+08:00", 100, 101, 99, 100),
                TestSupport.Bar("2024-01-02T09:05:00+08:00", 100, 110, 96, 108),
                TestSupport.Bar("2024-01-02T09:10:00+08:00", 108, 109, 90, 92),
                TestSupport.Bar("2024-01-02T09:15:00+08:00", 96, 97, 80, 85),
            ]);

        var trade = Assert.Single(report.Trades);
        Assert.Equal(100d, trade.EntryPrice);
        Assert.Equal(95d, trade.ExitPrice);
        Assert.Equal("Stop Loss", trade.ExitSignal);
        Assert.Equal(3, report.Signals.Single(s => s.Kind == SignalMarkerKind.Exit).BarIndex);
        Assert.Equal(-1000d, trade.Profit);
    }

    [Fact]
    public void Protective_stop_trigger_is_rounded_to_the_instrument_tick()
    {
        // 2100 currency / 200 point value = 10.5 points. 100 - 10.5 = 89.5, which rounds to 90.
        // The bar low is 90, so the rounded trigger fills and the unrounded 89.5 would be a different price.
        var report = TestSupport.Run(
            new ScriptStrategy(ctx =>
            {
                if (ctx.CurrentBarIndex == 0)
                {
                    ctx.Buy("LE", 1, OrderRequest.NextBarMarket());
                }

                if (ctx.CurrentBarIndex == 1)
                {
                    ctx.SetStopLoss(2100);
                }
            }),
            bars:
            [
                TestSupport.Bar("2024-01-02T09:00:00+08:00", 100, 101, 99, 100),
                TestSupport.Bar("2024-01-02T09:05:00+08:00", 100, 101, 90, 95),
            ]);

        var trade = Assert.Single(report.Trades);
        Assert.Equal(90d, trade.ExitPrice);
        Assert.True(Instrument.TaiwanIndexFutures.RoundToTick(trade.ExitPrice) == trade.ExitPrice);
    }

    [Fact]
    public void When_stop_and_target_both_touch_the_stop_fills()
    {
        var report = TestSupport.Run(
            new ScriptStrategy(ctx =>
            {
                if (ctx.CurrentBarIndex == 0)
                {
                    ctx.Buy("LE", 1, OrderRequest.NextBarMarket());
                }

                if (ctx.CurrentBarIndex == 1)
                {
                    ctx.SetStopLoss(1000);
                    ctx.SetProfitTarget(2000);
                }
            }),
            bars:
            [
                TestSupport.Bar("2024-01-02T09:00:00+08:00", 100, 100, 100, 100),
                TestSupport.Bar("2024-01-02T09:05:00+08:00", 100, 112, 94, 100),
            ]);

        var trade = Assert.Single(report.Trades);
        Assert.Equal("Stop Loss", trade.ExitSignal);
        Assert.Equal(95d, trade.ExitPrice);
    }

    [Fact]
    public void This_bar_on_close_fills_before_a_next_bar_market_order()
    {
        var report = TestSupport.Run(
            new ScriptStrategy(ctx =>
            {
                if (ctx.CurrentBarIndex == 0)
                {
                    ctx.Buy("LE", 1, OrderRequest.NextBarMarket());
                }

                if (ctx.CurrentBarIndex == 1)
                {
                    ctx.Sell("LX", 1, OrderRequest.NextBarMarket());
                    ctx.Sell("CloseOut", 1, OrderRequest.ThisBarOnClose());
                }
            }),
            bars:
            [
                TestSupport.Bar("2024-01-02T09:00:00+08:00", 100, 100, 100, 100),
                TestSupport.Bar("2024-01-02T09:05:00+08:00", 100, 112, 100, 110),
                TestSupport.Bar("2024-01-02T09:10:00+08:00", 50, 50, 50, 50),
            ]);

        var trade = Assert.Single(report.Trades);
        Assert.Equal(2, report.Fills.Count);
        Assert.Equal(110d, trade.ExitPrice);
        Assert.Equal("CloseOut", trade.ExitSignal);
        Assert.Equal(2000d, trade.Profit);
    }

    [Fact]
    public void Default_pyramiding_ignores_a_second_entry()
    {
        var report = TestSupport.Run(
            new ScriptStrategy(ctx =>
            {
                if (ctx.CurrentBarIndex is 0 or 1)
                {
                    ctx.Buy("LE", 1, OrderRequest.NextBarMarket());
                }
            }),
            bars:
            [
                TestSupport.Bar("2024-01-02T09:00:00+08:00", 100, 100, 100, 100),
                TestSupport.Bar("2024-01-02T09:05:00+08:00", 100, 101, 99, 100),
                TestSupport.Bar("2024-01-02T09:10:00+08:00", 110, 111, 109, 110),
            ]);

        Assert.Empty(report.Trades);
        Assert.Single(report.Fills);
        Assert.Equal(2, report.Orders.Count);
    }

    [Fact]
    public void Explicit_pyramiding_averages_the_two_entries()
    {
        var config = new BacktestConfig { MaxEntriesPerDirection = 2 };
        var report = TestSupport.Run(
            new ScriptStrategy(ctx =>
            {
                if (ctx.CurrentBarIndex is 0 or 1)
                {
                    ctx.Buy("LE", 1, OrderRequest.NextBarMarket());
                }

                if (ctx.CurrentBarIndex == 3)
                {
                    ctx.Sell("LX", 2, OrderRequest.ThisBarOnClose());
                }
            }),
            config,
            TestSupport.Bar("2024-01-02T09:00:00+08:00", 100, 100, 100, 100),
            TestSupport.Bar("2024-01-02T09:05:00+08:00", 100, 101, 99, 100),
            TestSupport.Bar("2024-01-02T09:10:00+08:00", 110, 111, 109, 110),
            TestSupport.Bar("2024-01-02T09:15:00+08:00", 110, 121, 110, 120));

        var trade = Assert.Single(report.Trades);
        Assert.Equal(2, trade.Quantity);
        Assert.Equal(105d, trade.EntryPrice);
        Assert.Equal(120d, trade.ExitPrice);
        Assert.Equal(6000d, trade.Profit);
        Assert.Equal(2, report.Signals.Count(s => s.Kind == SignalMarkerKind.Entry));
    }

    [Fact]
    public void Next_bar_stop_expires_when_it_is_not_reissued()
    {
        var report = TestSupport.Run(
            new ScriptStrategy(ctx =>
            {
                if (ctx.CurrentBarIndex == 0)
                {
                    ctx.Buy("LE", 1, OrderRequest.NextBarStop(105.4));
                }
            }),
            bars:
            [
                TestSupport.Bar("2024-01-02T09:00:00+08:00", 100, 100, 100, 100),
                TestSupport.Bar("2024-01-02T09:05:00+08:00", 100, 104, 99, 103),
                TestSupport.Bar("2024-01-02T09:10:00+08:00", 104, 110, 104, 109),
            ]);

        Assert.Empty(report.Fills);
        Assert.Equal(105d, Assert.Single(report.Orders).TriggerPrice);
    }

    [Fact]
    public void Buy_stop_gaps_through_and_fills_at_the_open()
    {
        var report = TestSupport.Run(
            new ScriptStrategy(ctx =>
            {
                if (ctx.CurrentBarIndex == 0)
                {
                    ctx.Buy("LE", 1, OrderRequest.NextBarStop(105));
                }
            }),
            bars:
            [
                TestSupport.Bar("2024-01-02T09:00:00+08:00", 100, 100, 100, 100),
                TestSupport.Bar("2024-01-02T09:05:00+08:00", 110, 112, 109, 111),
            ]);

        Assert.Equal(110d, Assert.Single(report.Fills).Price);
    }

    [Fact]
    public void Commission_is_charged_on_both_sides()
    {
        var report = TestSupport.Run(
            new ScriptStrategy(ctx =>
            {
                if (ctx.CurrentBarIndex == 0)
                {
                    ctx.Buy("LE", 1, OrderRequest.NextBarMarket());
                }

                if (ctx.CurrentBarIndex == 1)
                {
                    ctx.Sell("LX", 1, OrderRequest.ThisBarOnClose());
                }
            }),
            new BacktestConfig { CommissionPerContractPerSide = 10 },
            TestSupport.Bar("2024-01-02T09:00:00+08:00", 100, 100, 100, 100),
            TestSupport.Bar("2024-01-02T09:05:00+08:00", 100, 112, 100, 110));

        Assert.Equal(1980d, Assert.Single(report.Trades).Profit);
    }

    [Fact]
    public void OnTick_can_update_state_but_cannot_submit_orders()
    {
        var ticks = new[]
        {
            new Tick(DateTimeOffset.Parse("2024-01-02T09:00:30+08:00"), "TX~", 100, 1),
            new Tick(DateTimeOffset.Parse("2024-01-02T09:00:40+08:00"), "TX~", 101, 1),
        };
        var seen = 0;
        var data = new MultiDataSeries(
            [new DataStream(1, Instrument.TaiwanIndexFutures, Timeframe.Minutes(5), [TestSupport.Bar("2024-01-02T09:01:00+08:00", 100, 101, 99, 100)])],
            ticks);
        var counting = new ScriptStrategy(_ => { }, (_, _) => seen++);
        var config = new BacktestConfig { IntrabarOrderGeneration = true };
        TestSupport.Engine().Run(counting, data, config);
        Assert.Equal(2, seen);

        var ordering = new ScriptStrategy(_ => { }, (ctx, _) => ctx.Buy("LE", 1, OrderRequest.NextBarMarket()));
        Assert.Throws<InvalidOperationException>(() => TestSupport.Engine().Run(ordering, data, config));
    }
}
