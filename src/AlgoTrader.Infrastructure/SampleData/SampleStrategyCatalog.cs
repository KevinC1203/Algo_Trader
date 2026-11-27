using AlgoTrader.Application.Abstractions;
using AlgoTrader.Application.Backtesting;
using AlgoTrader.Application.Charts;
using AlgoTrader.Application.PowerLanguage;
using AlgoTrader.Application.Strategies;
using AlgoTrader.Domain.Backtest;
using AlgoTrader.Domain.Market;
using AlgoTrader.Domain.Trading;

namespace AlgoTrader.Infrastructure.SampleData;

public sealed class SampleStrategyCatalog : IStrategyCatalog
{
    private readonly IBacktestEngine _engine;
    private readonly SampleMarketLibrary _library;
    private readonly IReadOnlyList<IStrategyImporter> _importers;
    private readonly IReadOnlyList<StrategyChart> _charts;
    private readonly List<StrategyChart> _imported = [];
    private readonly Dictionary<string, Func<IStrategy>> _importedFactories = new(StringComparer.OrdinalIgnoreCase);
    private readonly Lock _gate = new();

    public SampleStrategyCatalog(IBacktestEngine engine, SampleMarketLibrary library, IEnumerable<IStrategyImporter> importers)
    {
        _engine = engine;
        _library = library;
        _importers = importers.ToArray();
        _charts = Build();
    }

    public IReadOnlyList<StrategyChart> List()
    {
        lock (_gate)
        {
            return _charts.Concat(_imported).ToArray();
        }
    }

    public StrategyChart Get(string id)
    {
        lock (_gate)
        {
            return _charts.Concat(_imported).FirstOrDefault(c => c.Id.Equals(id, StringComparison.OrdinalIgnoreCase))
                ?? throw new KeyNotFoundException($"Unknown strategy '{id}'.");
        }
    }

    public BacktestReport RerunNative(string id)
    {
        if (id.Equals("demo-hold", StringComparison.OrdinalIgnoreCase))
        {
            return RunDemo();
        }

        lock (_gate)
        {
            if (_importedFactories.TryGetValue(id, out var create))
            {
                return _engine.Run(create(), DemoData(), new BacktestConfig());
            }
        }

        throw new InvalidOperationException(
            $"'{id}' is shown from the MultiCharts trade list. Import a .txt, .el, or .pine study to re-run it on the sample session.");
    }

    public async Task<StrategyImportResult> ImportAsync(StrategyImportRequest request, CancellationToken cancellationToken = default)
    {
        var importer = _importers.FirstOrDefault(candidate => candidate.CanImport(request.FileName));
        if (importer is null)
        {
            return StrategyImportResult.Failed([$"No importer accepts '{request.FileName}'. Use .txt, .el, or .pine."]);
        }

        var imported = await importer.ImportAsync(request, cancellationToken);
        if (!imported.Success || imported.CreateStrategy is null || imported.StrategyId is null)
        {
            return imported;
        }

        var chart = RunImported(imported.StrategyId, imported.Name ?? imported.StrategyId, imported.CreateStrategy);
        lock (_gate)
        {
            _imported.RemoveAll(existing => existing.Id.Equals(chart.Id, StringComparison.OrdinalIgnoreCase));
            _imported.Add(chart);
            _importedFactories[chart.Id] = imported.CreateStrategy;
        }

        return imported;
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
                demoReport.Signals,
                demoReport.Trades,
                demoReport.WinRate,
                demoReport.MaxDrawdown),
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
            _library.MarkersFor(profile.Name),
            Pair(_library.TradeLegs.Where(leg => leg.Strategy.Equals(profile.Name, StringComparison.OrdinalIgnoreCase)).ToArray()));
    }

    private StrategyChart RunImported(string id, string name, Func<IStrategy> create)
    {
        var bars = _library.File("tx-5min-20241029.csv");
        var report = _engine.Run(create(), DemoData(), new BacktestConfig());
        return new StrategyChart(
            id,
            name,
            SampleMarketLibrary.Symbol,
            "5 min",
            "imported",
            "Imported",
            "Imported study, run on the 2024-10-29 TX day session.",
            report.NetProfit,
            report.TradeCount,
            "Backtest of the imported study on the sample session.",
            bars,
            report.Signals,
            report.Trades,
            report.WinRate,
            report.MaxDrawdown);
    }

    private MultiDataSeries DemoData()
    {
        var bars = _library.File("tx-5min-20241029.csv");
        return new MultiDataSeries(
        [
            new DataStream(1, Instrument.TaiwanIndexFutures, Timeframe.Minutes(5), bars, MaxBarsBack: 1),
        ]);
    }

    private BacktestReport RunDemo() => _engine.Run(new DemoHoldStrategy(), DemoData(), new BacktestConfig());

    private static IReadOnlyList<TradeRecord> Pair(IReadOnlyList<McTradeLeg> legs)
    {
        var trades = new List<TradeRecord>();
        for (var i = 0; i + 1 < legs.Count; i += 2)
        {
            var entry = legs[i];
            var exit = legs[i + 1];
            var side = entry.Action.Contains("Short", StringComparison.Ordinal) ? PositionSide.Short : PositionSide.Long;
            var profit = entry.Profit ?? 0d;
            trades.Add(new TradeRecord(
                entry.TradeNumber,
                entry.OrderNumber,
                exit.OrderNumber,
                side,
                entry.Signal,
                exit.Signal,
                entry.Time,
                exit.Time,
                entry.Price,
                exit.Price,
                entry.Quantity,
                profit,
                0,
                profit,
                0,
                0));
        }

        return trades;
    }
}
