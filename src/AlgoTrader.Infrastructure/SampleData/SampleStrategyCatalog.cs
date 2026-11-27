using AlgoTrader.Application.Abstractions;
using AlgoTrader.Application.Backtesting;
using AlgoTrader.Application.Charts;
using AlgoTrader.Application.PowerLanguage;
using AlgoTrader.Application.Strategies;
using AlgoTrader.Domain.Backtest;
using AlgoTrader.Domain.Market;

namespace AlgoTrader.Infrastructure.SampleData;

public sealed class SampleStrategyCatalog : IStrategyCatalog
{
    private readonly IBacktestEngine _engine;
    private readonly SampleMarketLibrary _library;
    private readonly IReadOnlyList<StrategyChart> _charts;

    public SampleStrategyCatalog(IBacktestEngine engine, SampleMarketLibrary library)
    {
        _engine = engine;
        _library = library;
        _charts = Build();
    }

    public IReadOnlyList<StrategyChart> List() => _charts;

    public StrategyChart Get(string id) =>
        _charts.FirstOrDefault(c => c.Id.Equals(id, StringComparison.OrdinalIgnoreCase))
        ?? throw new KeyNotFoundException($"Unknown strategy '{id}'.");

    public BacktestReport RerunNative(string id)
    {
        if (!id.Equals("demo-hold", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(
                $"'{id}' is a MultiCharts PowerLanguage profile. Phase 1 will compile it to IStrategy. Phase 0 only re-runs native strategies.");
        }

        return RunDemo();
    }

    private IReadOnlyList<StrategyChart> Build()
    {
        var demoReport = RunDemo();
        var demoBars = _library.File("tx-5min-20241029.csv");
        var charts = new List<StrategyChart>
        {
            new(
                "demo-hold",
                DemoHoldStrategy.StrategyName,
                SampleMarketLibrary.Symbol,
                "5 min",
                "native",
                "Backtest",
                new DemoHoldStrategy().Description,
                demoReport.NetProfit,
                demoReport.TradeCount,
                "Native engine on the 2024-10-29 TX day session.",
                demoBars,
                demoReport.Signals),
        };

        charts.Add(McChart("ob", "tx-14min-20241104-1114.csv"));
        charts.Add(McChart("tx-sx", "tx-5min-20241111.csv"));
        charts.Add(McChart("tx-ekel14", "tx-14min-20260109-0112.csv"));
        return charts;
    }

    private StrategyChart McChart(string id, string file)
    {
        var profile = McGoldenStrategyCatalog.Require(id);
        return new StrategyChart(
            profile.Id,
            profile.Name,
            profile.Symbol,
            profile.Compression,
            "powerlanguage",
            "Golden fixture",
            profile.Notes,
            profile.FullReportNetProfit,
            profile.FullReportTrades,
            "Chart window is one round-trip from the MultiCharts trade list. Net profit is the full report, not this window.",
            _library.File(file),
            _library.MarkersFor(profile.Name));
    }

    private BacktestReport RunDemo()
    {
        var bars = _library.File("tx-5min-20241029.csv");
        var data = new MultiDataSeries(
        [
            new DataStream(1, Instrument.TaiwanIndexFutures, Timeframe.Minutes(5), bars, MaxBarsBack: 1),
        ]);
        return _engine.Run(new DemoHoldStrategy(), data, new BacktestConfig());
    }
}
