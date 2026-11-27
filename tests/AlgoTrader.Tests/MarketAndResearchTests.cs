using AlgoTrader.Application.Abstractions;
using AlgoTrader.Application.Execution;
using AlgoTrader.Application.Market;
using AlgoTrader.Application.Optimization;
using AlgoTrader.Application.Portfolio;
using AlgoTrader.Application.PowerLanguage;
using AlgoTrader.Domain.Backtest;
using AlgoTrader.Domain.Market;
using AlgoTrader.Domain.Trading;
using AlgoTrader.Infrastructure.FubonNeo;
using AlgoTrader.Infrastructure.PowerLanguage;
using AlgoTrader.Infrastructure.Notifications;
using AlgoTrader.Infrastructure.SampleData;
using AlgoTrader.Infrastructure.Storage;
using Microsoft.Extensions.Options;

namespace AlgoTrader.Tests;

public class MarketAndResearchTests
{
    [Fact]
    public void Calendar_day_high_low_close_do_not_peek_at_later_bars()
    {
        var bars = new[]
        {
            TestSupport.Bar("2024-01-02T09:00:00+08:00", 10, 12, 9, 11),
            TestSupport.Bar("2024-01-02T09:05:00+08:00", 11, 15, 8, 14),
            TestSupport.Bar("2024-01-03T09:00:00+08:00", 14, 16, 13, 15),
            TestSupport.Bar("2024-01-04T09:00:00+08:00", 15, 18, 7, 9),
        };
        var days = new CalendarDayCalculator(bars);

        Assert.Equal(12d, days.HighD(0, 0));
        Assert.Equal(15d, days.HighD(1, 0));
        Assert.Equal(8d, days.LowD(1, 0));
        Assert.Equal(14d, days.CloseD(1, 0));
        Assert.Equal(15d, days.HighD(2, 1));
        Assert.Equal(8d, days.LowD(3, 2));
        Assert.Equal(14d, days.CloseD(3, 2));
        Assert.Equal(15d, days.HighD(3, 2));
        Assert.Throws<InvalidOperationException>(() => days.HighD(0, 1));
    }

    [Fact]
    public void Data2_updates_only_when_its_bar_has_closed()
    {
        var primary = new[]
        {
            TestSupport.Bar("2024-01-02T10:00:00+08:00", 1, 1, 1, 1),
            TestSupport.Bar("2024-01-02T10:05:00+08:00", 2, 2, 2, 2),
            TestSupport.Bar("2024-01-02T10:10:00+08:00", 3, 3, 3, 3),
            TestSupport.Bar("2024-01-02T10:15:00+08:00", 4, 4, 4, 4),
            TestSupport.Bar("2024-01-02T10:20:00+08:00", 5, 5, 5, 5),
        };
        var secondary = new[]
        {
            TestSupport.Bar("2024-01-02T10:10:00+08:00", 10, 30, 10, 30),
            TestSupport.Bar("2024-01-02T10:20:00+08:00", 30, 50, 30, 50),
        };
        var data = new MultiDataSeries(
        [
            new DataStream(1, Instrument.TaiwanIndexFutures, Timeframe.Minutes(5), primary),
            new DataStream(2, Instrument.TaiwanIndexFutures, Timeframe.Minutes(10), secondary, MaxBarsBack: 0),
        ]);

        var seen = new List<(int Index, double? Close, int Count)>();
        var strategy = new ScriptStrategy(ctx =>
        {
            double? close = ctx.Bars(2).Count == 0 ? null : ctx.Close(2);
            seen.Add((ctx.CurrentBarIndex, close, ctx.Bars(2).Count));
        });

        TestSupport.Engine().Run(strategy, data, new BacktestConfig());

        Assert.DoesNotContain(seen, row => row.Index < 2);
        Assert.Equal((2, (double?)30d, 1), seen[0]);
        Assert.Equal((3, (double?)30d, 1), seen[1]);
        Assert.Equal(50d, seen.Single(row => row.Index == 4).Close);
        Assert.Equal(30d, seen.Single(row => row.Index == 3).Close);
    }

    [Fact]
    public void Data2_max_bars_back_waits_for_two_closed_bars()
    {
        var calls = 0;
        var data = TwoStreams();
        var strategy = new ScriptStrategy(
            ctx =>
            {
                calls++;
                Assert.True(ctx.Bars(2).Count >= 2);
                Assert.Equal(30d, ctx.Close(2, 1));
            },
            maxBarsBack: new Dictionary<int, int> { [2] = 1 });
        TestSupport.Engine().Run(strategy, data, new BacktestConfig());
        Assert.Equal(2, calls);
    }

    [Fact]
    public void Time_volume_and_chart_transforms_build_local_bars()
    {
        var aggregator = new BarAggregator();
        var ticks = new[]
        {
            Tick("2024-01-02T00:00:10Z", 10, 1),
            Tick("2024-01-02T00:00:40Z", 12, 1),
            Tick("2024-01-02T00:01:05Z", 9, 2),
        };

        var minutes = aggregator.AggregateTime(ticks, TimeSpan.FromMinutes(1));
        Assert.Equal(2, minutes.Count);
        Assert.Equal(new DateTimeOffset(2024, 1, 2, 0, 1, 0, TimeSpan.Zero), minutes[0].Timestamp);
        Assert.Equal(10d, minutes[0].Open);
        Assert.Equal(12d, minutes[0].High);
        Assert.Equal(10d, minutes[0].Low);
        Assert.Equal(12d, minutes[0].Close);
        Assert.Equal(2d, minutes[0].Volume);
        Assert.Equal(9d, minutes[1].Close);
        Assert.Equal(2d, minutes[1].Volume);

        var volume = aggregator.AggregateVolume(
            [Tick("2024-01-02T00:00:01Z", 10, 3), Tick("2024-01-02T00:00:02Z", 11, 3), Tick("2024-01-02T00:00:03Z", 12, 1)],
            5);
        Assert.Equal(2, volume.Count);
        Assert.Equal(6d, volume[0].Volume);
        Assert.Equal(11d, volume[0].Close);

        var range = aggregator.AggregateRange(
            [Tick("2024-01-02T00:00:01Z", 10, 1), Tick("2024-01-02T00:00:02Z", 11, 1), Tick("2024-01-02T00:00:03Z", 14, 1)],
            3);
        Assert.Equal(10d, Assert.Single(range).Open);
        Assert.Equal(14d, range[0].Close);

        var source = new[]
        {
            TestSupport.Bar("2024-01-02T09:00:00+08:00", 10, 12, 8, 10),
            TestSupport.Bar("2024-01-02T09:05:00+08:00", 10, 14, 10, 14),
        };
        var heikin = aggregator.ToHeikinAshi(source);
        Assert.Equal(10d, heikin[0].Open);
        Assert.Equal(10d, heikin[0].Close);
        Assert.Equal(12d, heikin[0].High);
        Assert.Equal(8d, heikin[0].Low);
        Assert.Equal(10d, heikin[1].Open);
        Assert.Equal(12d, heikin[1].Close);

        var renkoSource = new[]
        {
            TestSupport.Bar("2024-01-02T09:00:00+08:00", 100, 100, 100, 100),
            TestSupport.Bar("2024-01-02T09:05:00+08:00", 102, 102, 102, 102),
            TestSupport.Bar("2024-01-02T09:10:00+08:00", 105, 105, 105, 105),
        };
        var renko = aggregator.ToRenko(renkoSource, 2);
        Assert.Equal(2, renko.Count);
        Assert.Equal(100d, renko[0].Open);
        Assert.Equal(102d, renko[0].Close);
        Assert.Equal(102d, renko[1].Open);
        Assert.Equal(104d, renko[1].Close);

        var tickBars = aggregator.AggregateTick(ticks, 2);
        Assert.Equal(2, tickBars.Count);
        Assert.Equal(2d, tickBars[0].Volume);

        Assert.NotEmpty(aggregator.ToKagi(renkoSource, 2));
        Assert.NotEmpty(aggregator.ToLineBreak(renkoSource, 3));
        Assert.NotEmpty(aggregator.ToPointAndFigure(renkoSource, 1, 3));
    }

    [Fact]
    public async Task Grid_search_picks_the_more_profitable_exit_and_walks_forward()
    {
        var bars = Enumerable.Range(0, 12)
            .Select(i =>
            {
                var time = new DateTimeOffset(2024, 1, 2, 9, 0, 0, TimeSpan.FromHours(8)).AddMinutes(i * 5);
                var price = 100d + i;
                return new Bar(time, price, price, price, price, 1);
            })
            .ToArray();
        var data = TestSupport.Series(bars);
        var grid = new Dictionary<string, IReadOnlyList<double>> { ["exit"] = [3, 4, 5] };
        var optimizer = new GridParameterOptimizer(TestSupport.Engine());
        var result = await optimizer.OptimizeAsync(new OptimizationRequest(CreateExitStrategy, data, new BacktestConfig(), grid));

        Assert.Equal(3, result.Trials.Count);
        Assert.Equal(5d, result.Best!.Parameters["exit"]);
        Assert.True(result.Best.NetProfit > result.Trials.Single(t => t.Parameters["exit"] == 3).NetProfit);

        var walk = await optimizer.WalkForwardAsync(new WalkForwardRequest(
            CreateExitStrategy,
            data,
            new BacktestConfig(),
            grid,
            [new WalkForwardWindow(0, 8, 8, 12)]));
        Assert.Equal(5d, Assert.Single(walk.Slices).ChosenParameters["exit"]);
    }

    [Fact]
    public void Portfolio_combiner_sums_profits_in_exit_order()
    {
        var firstExit = DateTimeOffset.Parse("2024-01-03T09:00:00+08:00");
        var secondExit = DateTimeOffset.Parse("2024-01-02T09:00:00+08:00");
        var reports = new (string Name, BacktestReport Report)[]
        {
            ("A", ReportWith(Trade(1, firstExit, 1000))),
            ("B", ReportWith(Trade(2, secondExit, -400))),
        };
        var combined = new PortfolioReportCombiner().Combine(reports, 100_000);
        Assert.Equal(-400d + 1000d, combined.NetProfit);
        Assert.Equal("B", combined.TradesByExitTime[0].ExitSignal);
        Assert.Equal(400d, combined.MaxDrawdown);
        Assert.Equal(100_600d, combined.EndingEquity);
    }

    [Fact]
    public void Position_sync_reports_signed_quantity_drift()
    {
        var sync = new PositionSynchronizer();
        var match = sync.Reconcile(new Position(PositionSide.Long, 2, 100), new Position(PositionSide.Long, 2, 100));
        Assert.True(match.InSync);
        var drift = sync.Reconcile(new Position(PositionSide.Long, 1, 100), new Position(PositionSide.Short, 1, 100));
        Assert.False(drift.InSync);
        Assert.Equal(-2, drift.QuantityDelta);
    }

    [Fact]
    public async Task PowerLanguage_compiler_emits_an_IStrategy_without_PowerBridge()
    {
        var compiler = new PowerLanguageCompiler(new CustomFunctionRegistry());
        Assert.Contains("Data2..DataN", compiler.Capabilities.Batch1);
        Assert.Contains("intrabar order generation", compiler.Capabilities.Batch2);
        var result = await compiler.CompileAsync(new PowerLanguageSource("Tiny", "buy(\"LE\") next bar at market;"));
        Assert.True(result.Success);
        Assert.Equal("Tiny", result.GeneratedStrategyName);
        Assert.NotNull(result.CreateStrategy);
        Assert.Contains(result.Diagnostics, line => line.Contains("PowerBridge", StringComparison.Ordinal));
        Assert.Equal(3, McGoldenStrategyCatalog.All.Count);
    }

    [Fact]
    public async Task Fubon_sample_adapter_backfills_a_missing_bar()
    {
        var library = new SampleMarketLibrary();
        var repository = new InMemoryBarRepository();
        var provider = new FubonNeoMarketDataProvider(repository, library, Options.Create(new FubonNeoOptions()));
        var key = new BarSeriesKey("TX~", "5 min");
        var all = library.Series[key];
        repository.Replace(key, all.Skip(1).ToArray());

        var health = await provider.GetHealthAsync();
        Assert.Equal(ConnectionState.Connected, health.State);
        Assert.Contains("2.5.0", health.Detail, StringComparison.Ordinal);

        var result = await provider.BackfillAsync(new BackfillRequest(key, all[0].Timestamp, all[^1].Timestamp));
        Assert.Equal(1, result.BarsInserted);
        Assert.Equal(all.Count, repository.Get(key).Count);
    }

    [Fact]
    public async Task Telegram_channel_does_not_call_the_network()
    {
        var telegram = new TelegramNotificationService();
        await telegram.NotifyAsync(new Notification("fill", "LE", DateTimeOffset.UtcNow, "info"));
        Assert.Contains("not configured", telegram.LastSkipReason, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Parser_reads_the_multicharts_header_and_tx_timestamp()
    {
        const string text = """
            <Date>, <Time>, <Open>, <High>, <Low>, <Close>, <Volume>
            2024/10/29,08:50:00,23137,23148,23089,23105,6898
            """;
        var bar = Assert.Single(MultiChartsBarParser.Parse(text));
        Assert.Equal(new DateTimeOffset(2024, 10, 29, 8, 50, 0, TimeSpan.FromHours(8)), bar.Timestamp);
        Assert.Equal(23137d, bar.Open);
        Assert.Equal(23105d, bar.Close);
        Assert.Equal(6898d, bar.Volume);
    }

    private static MultiDataSeries TwoStreams()
    {
        var primary = new[]
        {
            TestSupport.Bar("2024-01-02T10:00:00+08:00", 1, 1, 1, 1),
            TestSupport.Bar("2024-01-02T10:05:00+08:00", 2, 2, 2, 2),
            TestSupport.Bar("2024-01-02T10:10:00+08:00", 3, 3, 3, 3),
            TestSupport.Bar("2024-01-02T10:15:00+08:00", 4, 4, 4, 4),
            TestSupport.Bar("2024-01-02T10:20:00+08:00", 5, 5, 5, 5),
            TestSupport.Bar("2024-01-02T10:25:00+08:00", 6, 6, 6, 6),
        };
        var secondary = new[]
        {
            TestSupport.Bar("2024-01-02T10:10:00+08:00", 10, 30, 10, 30),
            TestSupport.Bar("2024-01-02T10:20:00+08:00", 30, 50, 30, 50),
        };
        return new MultiDataSeries(
        [
            new DataStream(1, Instrument.TaiwanIndexFutures, Timeframe.Minutes(5), primary),
            new DataStream(2, Instrument.TaiwanIndexFutures, Timeframe.Minutes(10), secondary),
        ]);
    }

    private static IStrategy CreateExitStrategy(IReadOnlyDictionary<string, double> parameters)
    {
        var exit = (int)parameters["exit"];
        return new ScriptStrategy(ctx =>
        {
            if (ctx.CurrentBarIndex == 0 && ctx.MarketPosition == PositionSide.Flat)
            {
                ctx.Buy("LE", 1, OrderRequest.NextBarMarket());
            }

            if (ctx.CurrentBarIndex == exit && ctx.MarketPosition == PositionSide.Long)
            {
                ctx.Sell("LX", 1, OrderRequest.ThisBarOnClose());
            }
        });
    }

    private static TradeRecord Trade(int number, DateTimeOffset exit, double profit) => new(
        number, 1, 2, PositionSide.Long, "LE", number == 1 ? "A" : "B",
        exit.AddHours(-1), exit, 100, 100, 1, profit, 0, profit, 0, 0);

    private static BacktestReport ReportWith(TradeRecord trade) => new(
        "x",
        new BacktestConfig(),
        [trade],
        [],
        [],
        [],
        [],
        trade.Profit,
        Math.Max(trade.Profit, 0),
        Math.Max(-trade.Profit, 0),
        0,
        100_000 + trade.Profit,
        trade.Profit > 0 ? 1 : 0,
        trade.Profit < 0 ? 1 : 0);

    private static Tick Tick(string iso, double price, double size) =>
        new(DateTimeOffset.Parse(iso), "TX~", price, size);
}
