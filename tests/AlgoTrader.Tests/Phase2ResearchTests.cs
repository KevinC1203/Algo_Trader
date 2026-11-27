using AlgoTrader.Application.Abstractions;
using AlgoTrader.Application.Backtesting;
using AlgoTrader.Application.Execution;
using AlgoTrader.Application.Optimization;
using AlgoTrader.Application.Portfolio;
using AlgoTrader.Domain.Backtest;
using AlgoTrader.Domain.Market;
using AlgoTrader.Domain.Trading;
using AlgoTrader.Infrastructure.Storage;

namespace AlgoTrader.Tests;

public class Phase2ResearchTests
{
    private static readonly TimeSpan Taipei = TimeSpan.FromHours(8);

    [Fact]
    public void Reconciler_amends_a_repeated_order_and_cancels_one_that_is_not_resent()
    {
        var original = new DesiredOrder("LE", OrderAction.Buy, OrderType.Stop, OrderTiming.NextBar, 1, 100);
        var working = new List<WorkingOrder> { new() { Id = 7, Spec = original } };

        var amended = OrderIntentReconciler.Diff(working, [original with { Price = 101 }]);
        var amend = Assert.Single(amended);
        Assert.Equal(IntentChange.Amend, amend.Change);
        Assert.Equal(7, amend.WorkingId);
        Assert.Equal(101d, amend.Order.Price);

        var cancelled = OrderIntentReconciler.Diff(working, []);
        Assert.Equal(IntentChange.Cancel, Assert.Single(cancelled).Change);

        var added = OrderIntentReconciler.Diff([], [original with { SignalName = "LX", Action = OrderAction.Sell }]);
        Assert.Equal(IntentChange.Submit, Assert.Single(added).Change);
    }

    [Fact]
    public void Fill_simulator_handles_market_stop_and_limit_including_gaps()
    {
        var bar = new Bar(At(9, 0), 100, 110, 90, 105, 1);
        Assert.Equal(100d, FillSimulator.OnBar(Order("M", OrderAction.Buy, OrderType.Market, null), bar).Price);

        var buyStop = FillSimulator.OnBar(Order("S", OrderAction.Buy, OrderType.Stop, 105), bar);
        Assert.True(buyStop.Filled);
        Assert.Equal(105d, buyStop.Price);

        var gapped = new Bar(At(9, 1), 108, 112, 107, 111, 1);
        Assert.Equal(108d, FillSimulator.OnBar(Order("S", OrderAction.Buy, OrderType.Stop, 105), gapped).Price);

        var buyLimit = FillSimulator.OnBar(Order("L", OrderAction.Buy, OrderType.Limit, 95), bar);
        Assert.Equal(95d, buyLimit.Price);
        var gapLimit = new Bar(At(9, 2), 94, 96, 93, 95, 1);
        Assert.Equal(94d, FillSimulator.OnBar(Order("L", OrderAction.Buy, OrderType.Limit, 95), gapLimit).Price);

        var sellStop = FillSimulator.OnBar(Order("SS", OrderAction.Sell, OrderType.Stop, 95), bar);
        Assert.Equal(95d, sellStop.Price);
        Assert.False(FillSimulator.OnBar(Order("SS", OrderAction.Sell, OrderType.Stop, 80), bar).Filled);
    }

    [Fact]
    public void Stop_fills_before_target_when_the_bar_touches_both()
    {
        var bar = new Bar(At(9, 0), 100, 110, 90, 100, 1);
        var hit = FillSimulator.TryProtection(PositionSide.Long, bar, 95, 105, out var price, out var reason);
        Assert.True(hit);
        Assert.Equal("Stop Loss", reason);
        Assert.Equal(95d, price);
    }

    [Fact]
    public void Taiwan_index_costs_charge_commission_and_transaction_tax_per_side()
    {
        var tx = CostSchedule.TaiwanIndexFutures;
        Assert.Equal(40d, tx.Commission(1));
        Assert.Equal(80d, tx.Tax(20_000, 200, 1));
        Assert.Equal(120d, tx.SideTotal(20_000, 200, 1));
        Assert.Equal(25d, CostSchedule.StockFutures.Commission(1));
        Assert.Equal(101d, new CostSchedule(40, 2e-5, 1).Slip(OrderAction.Buy, 100, 1));
        Assert.Equal(99d, new CostSchedule(0, 0, 1).Slip(OrderAction.Sell, 100, 1));

        var stressed = Robustness.StressCosts(
            [Trade(100, 100, 1, 0)],
            Instrument.TaiwanIndexFutures,
            CostSchedule.None,
            [("tx", new CostSchedule(40, 2e-5, 1))]);
        var point = Assert.Single(stressed);
        var tax = (100 * 200 * 2e-5) * 2;
        var expectedExtra = 80d + tax + (1d * 2d * 200d);
        Assert.Equal(expectedExtra, point.ExtraCost, 6);
        Assert.Equal(-expectedExtra, point.NetProfit, 6);
    }

    [Fact]
    public void Event_engine_marks_entries_and_exits_and_labels_iog_precision()
    {
        var bars = new[]
        {
            Flat(0, 100),
            Flat(1, 110),
            Flat(2, 120),
            Flat(3, 130),
        };
        var counts = new Dictionary<StrategyEventKind, int>();
        var strategy = new CallbackStrategy(
            ctx =>
            {
                if (ctx.MarketPosition == PositionSide.Flat && ctx.CurrentBarIndex == 0)
                {
                    ctx.Buy("LE", 1, OrderRequest.NextBarMarket());
                }
                else if (ctx.MarketPosition == PositionSide.Long && ctx.CurrentBarIndex >= 2)
                {
                    ctx.Sell("LX", 1, OrderRequest.ThisBarOnClose());
                }
            },
            kind => counts[kind] = counts.GetValueOrDefault(kind) + 1);

        var report = new EventBacktestEngine().Run(strategy, TestSupport.Series(bars), new ResearchConfig { Costs = CostSchedule.None });
        var trade = Assert.Single(report.Report.Trades);
        Assert.Equal(110d, trade.EntryPrice);
        Assert.Equal(120d, trade.ExitPrice);
        Assert.Equal(2_000d, trade.Profit);
        Assert.Contains(report.Markers, marker => marker.Kind == SignalMarkerKind.Entry && marker.Name == "LE");
        Assert.Contains(report.Markers, marker => marker.Kind == SignalMarkerKind.Exit && marker.Name == "LX");
        Assert.Equal(BacktestPrecision.BarClose, report.Precision);
        Assert.True(counts[StrategyEventKind.Timer] >= 1);
        Assert.True(counts[StrategyEventKind.BarClose] >= 1);

        var magnified = new EventBacktestEngine().Run(
            strategy,
            TestSupport.Series(bars),
            new ResearchConfig { Costs = CostSchedule.None, IntrabarOrderGeneration = true });
        Assert.Equal(BacktestPrecision.MagnifiedOneMinute, magnified.Precision);
        Assert.True(counts[StrategyEventKind.Tick] > 0);

        var tick = new Tick(bars[1].Timestamp, "TX~", 110, 1);
        var withTick = new EventBacktestEngine().Run(
            strategy,
            new MultiDataSeries([new DataStream(1, Instrument.TaiwanIndexFutures, Timeframe.Minutes(1), bars)], [tick]),
            new ResearchConfig { Costs = CostSchedule.None, IntrabarOrderGeneration = true });
        Assert.Equal(BacktestPrecision.Tick, withTick.Precision);
    }

    [Fact]
    public void Magnifier_walks_up_and_down_bars_in_ohlc_order()
    {
        var up = new Bar(At(9, 0), 10, 12, 9, 11, 1);
        Assert.Equal([10d, 9d, 12d, 11d], BarMagnifier.Path(up));
        var down = new Bar(At(9, 1), 11, 12, 9, 10, 1);
        Assert.Equal([11d, 12d, 9d, 10d], BarMagnifier.Path(down));
    }

    [Fact]
    public void Indicator_cache_and_bar_columns_are_private_to_one_engine()
    {
        var bars = Enumerable.Range(0, 4).Select(i => Flat(i, 10 + i)).ToArray();
        var columns = new BarColumns(bars);
        Assert.Equal(bars[2].Close, columns.Close(2));
        var cache = new IndicatorCache();
        var first = cache.Sma(columns, 2);
        var second = cache.Sma(columns, 2);
        Assert.Same(first, second);
        Assert.Equal(1, cache.Misses);
        Assert.Equal(10.5d, first[1]);
    }

    [Fact]
    public void Walk_forward_calendar_slices_rolling_and_anchored_months()
    {
        var times = Enumerable.Range(0, 49)
            .Select(month => new DateTimeOffset(2020, 1, 1, 0, 0, 0, Taipei).AddMonths(month))
            .ToArray();
        var rolling = WalkForwardCalendar.Slice(times, 24, 6, 6, WalkForwardStyle.Rolling);
        Assert.Equal(4, rolling.Count);
        Assert.Equal(0, rolling[0].InSampleStart);
        Assert.Equal(24, rolling[0].InSampleEnd);
        Assert.Equal(24, rolling[0].OutSampleStart);
        Assert.Equal(30, rolling[0].OutSampleEnd);
        Assert.Equal(6, rolling[1].InSampleStart);

        var anchored = WalkForwardCalendar.Slice(times, 24, 6, 6, WalkForwardStyle.Anchored);
        Assert.Equal(4, anchored.Count);
        Assert.All(anchored, window => Assert.Equal(0, window.InSampleStart));
        Assert.Equal(30, anchored[1].InSampleEnd);
        Assert.Equal(36, anchored[1].OutSampleEnd);
    }

    [Fact]
    public void Plateau_center_monte_carlo_and_genetic_search_are_deterministic()
    {
        var trials = new[]
        {
            Trial(1, 5),
            Trial(2, 10),
            Trial(3, 10),
            Trial(4, 10),
        };
        Assert.Equal(3d, ResearchTrials.SelectPlateauCenter(trials, 0).Parameters["p"]);
        var unstable = Robustness.CheckPlateau([Trial(1, 1), Trial(2, 5), Trial(3, 10), Trial(4, 9), Trial(5, 2)], 0.2);
        Assert.False(unstable.Stable);
        var stable = Robustness.CheckPlateau([Trial(1, 8), Trial(2, 10), Trial(3, 9)], 0.2);
        Assert.True(stable.Stable);

        var trades = new[] { Trade(1, 1, 1, 10), Trade(1, 1, 1, -50), Trade(1, 1, 1, 10) };
        var once = Robustness.ShuffleTrades(trades, 100, 64, 7);
        var twice = Robustness.ShuffleTrades(trades, 100, 64, 7);
        Assert.Equal(once.MedianDrawdown, twice.MedianDrawdown);
        Assert.True(once.Percentile95Drawdown >= once.MedianDrawdown);
        Assert.True(once.Percentile5Drawdown <= once.MedianDrawdown);

        var grid = new Dictionary<string, IReadOnlyList<double>>
        {
            ["x"] = Enumerable.Range(0, 9).Select(value => (double)value).ToArray(),
            ["y"] = Enumerable.Range(0, 9).Select(value => (double)value).ToArray(),
        };
        var found = GeneticSearch.Run(grid, map => -Math.Abs(map["x"] - 4) - Math.Abs(map["y"] - 2), 40, 30, 1);
        Assert.Equal(4d, found["x"]);
        Assert.Equal(2d, found["y"]);
    }

    [Fact]
    public void Walk_forward_study_and_portfolio_parquet_are_produced()
    {
        var bars = Enumerable.Range(0, 49)
            .Select(month =>
            {
                var time = new DateTimeOffset(2020, 1, 1, 0, 0, 0, Taipei).AddMonths(month);
                var price = 100d + month;
                return new Bar(time, price, price, price, price, 1);
            })
            .ToArray();
        var data = TestSupport.Series(bars);
        var grid = new Dictionary<string, IReadOnlyList<double>> { ["hold"] = [2d, 4d] };
        var study = new ResearchOptimizer().WalkForward(
            parameters => new HoldStrategy((int)parameters["hold"]),
            data,
            new ResearchConfig { Costs = CostSchedule.None },
            grid,
            OptimizationObjective.NetProfitOverDrawdown,
            24,
            6,
            6,
            WalkForwardStyle.Rolling);
        Assert.NotEmpty(study.Windows);
        Assert.NotNull(study.WalkForwardEfficiency);
        Assert.NotEmpty(study.Heatmap);
        Assert.NotEmpty(study.StitchedOutOfSampleEquity);
        Assert.InRange(study.Consistency, 0, 1);

        var first = new EventBacktestEngine().Run(new HoldStrategy(2), data, new ResearchConfig { Costs = CostSchedule.None }).Report;
        var secondBars = bars.Select(bar => new Bar(bar.Timestamp.AddDays(3), bar.Open, bar.Close + 1, bar.Low, bar.Close + 1, bar.Volume)).ToArray();
        var second = new EventBacktestEngine().Run(new HoldStrategy(3), TestSupport.Series(secondBars), new ResearchConfig { Costs = CostSchedule.None }).Report;
        var root = Path.Combine(Path.GetTempPath(), "algotrader-research-" + Guid.NewGuid().ToString("N"));
        using var store = new DuckDbResearchStore(root);
        store.Write("A", first.Trades);
        store.Write("B", second.Trades);
        var stored = store.Read();
        Assert.Equal(first.Trades.Count + second.Trades.Count, stored.Count);
        Assert.True(File.Exists(Path.Combine(root, "trades-A.parquet")));
        var analytics = PortfolioAnalytics.Build([("A", first), ("B", second)], 100_000);
        Assert.Equal(2, analytics.Correlation.Length);
        Assert.Equal(1d, analytics.Correlation[0][0]);
        Assert.NotEmpty(analytics.MonthlyHeatmap);
        Assert.True(analytics.Combined.TradesByExitTime.Zip(analytics.Combined.TradesByExitTime.Skip(1)).All(pair => pair.First.ExitTime <= pair.Second.ExitTime));
    }

    [Fact]
    public void Grid_of_ten_thousand_streams_into_duckdb()
    {
        var bars = Enumerable.Range(0, 24).Select(i => Flat(i, 100 + (i % 5))).ToArray();
        var data = TestSupport.Series(bars);
        var grid = new Dictionary<string, IReadOnlyList<double>>
        {
            ["hold"] = Enumerable.Range(1, 100).Select(value => (double)value).ToArray(),
            ["bias"] = Enumerable.Range(0, 100).Select(value => (double)value).ToArray(),
        };
        var root = Path.Combine(Path.GetTempPath(), "algotrader-opt-" + Guid.NewGuid().ToString("N"));
        using var store = new DuckDbResearchStore(root);
        var benchmark = new ResearchOptimizer().OptimizeGrid(
            parameters => new HoldStrategy((int)parameters["hold"]),
            data,
            new ResearchConfig { Costs = CostSchedule.None },
            grid,
            OptimizationObjective.NetProfit,
            store);
        Assert.Equal(10_000, benchmark.Combinations);
        Assert.Equal(10_000, benchmark.Trials.Count);
        Assert.NotNull(benchmark.Best);
        Assert.True(benchmark.Elapsed > TimeSpan.Zero);
        Assert.Equal(10_000, store.ReadAll().Count);
        Console.WriteLine($"PHASE2_10K_MS {benchmark.Elapsed.TotalMilliseconds:F1}");
    }

    private static DesiredOrder Order(string name, OrderAction action, OrderType type, double? price) =>
        new(name, action, type, OrderTiming.NextBar, 1, price);

    private static Bar Flat(int index, double price)
    {
        var time = new DateTimeOffset(2024, 10, 29, 9, 0, 0, Taipei).AddMinutes(index);
        return new Bar(time, price, price, price, price, 1);
    }

    private static DateTimeOffset At(int hour, int minute) =>
        new(2024, 10, 29, hour, minute, 0, Taipei);

    private static ResearchTrial Trial(double parameter, double score) =>
        new(new Dictionary<string, double> { ["p"] = parameter }, score, 1, score, 1);

    private static TradeRecord Trade(double entry, double exit, int quantity, double profit) => new(
        1, 1, 2, PositionSide.Long, "LE", "LX", At(9, 0), At(9, 5), entry, exit, quantity, profit, 0, profit, 0, 0);

    private sealed class CallbackStrategy : StrategyBase
    {
        private readonly Action<IStrategyContext> _onBar;
        private readonly Action<StrategyEventKind> _onEvent;

        public CallbackStrategy(Action<IStrategyContext> onBar, Action<StrategyEventKind> onEvent)
        {
            _onBar = onBar;
            _onEvent = onEvent;
        }

        public override string Name => "callback";

        public override void OnBarClose(IStrategyContext context) => _onBar(context);

        public override void OnEvaluate(IStrategyContext context, StrategyEventKind kind) => _onEvent(kind);
    }

    private sealed class HoldStrategy : StrategyBase
    {
        private readonly int _hold;

        public HoldStrategy(int hold)
        {
            _hold = Math.Max(1, hold);
        }

        public override string Name => "hold";

        public override void OnBarClose(IStrategyContext context)
        {
            if (context.MarketPosition == PositionSide.Flat && context.CurrentBarIndex == 0)
            {
                context.Buy("LE", 1, OrderRequest.NextBarMarket());
            }
            else if (context.MarketPosition == PositionSide.Long && context.CurrentBarIndex >= _hold)
            {
                context.Sell("LX", 1, OrderRequest.ThisBarOnClose());
            }
        }
    }
}
