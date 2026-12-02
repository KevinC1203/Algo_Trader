using System.Globalization;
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
    private readonly IBacktestBarLibrary? _bars;
    private readonly IReadOnlyList<IStrategyImporter> _importers;
    private readonly List<StrategyChart> _charts;
    private readonly List<StrategyChart> _imported = [];
    private readonly Dictionary<string, Func<IReadOnlyDictionary<string, double>, IStrategy>> _importedFactories = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, IReadOnlyList<StrategyParameter>> _importedInputs = new(StringComparer.OrdinalIgnoreCase);
    private readonly Lock _gate = new();

    public SampleStrategyCatalog(
        IBacktestEngine engine,
        SampleMarketLibrary library,
        IEnumerable<IStrategyImporter> importers,
        IBacktestBarLibrary? bars = null)
    {
        _engine = engine;
        _library = library;
        _bars = bars;
        _importers = importers.ToArray();
        _charts = Build().ToList();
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
            var matches = _charts.Concat(_imported)
                .Where(chart => chart.Id.Equals(id, StringComparison.OrdinalIgnoreCase))
                .ToArray();
            if (matches.Length > 1)
            {
                throw new InvalidOperationException(
                    $"Strategy id '{id}' is ambiguous ({matches.Length} catalog entries).");
            }

            if (matches.Length == 0)
            {
                throw new KeyNotFoundException($"Unknown strategy '{id}'.");
            }

            return matches[0];
        }
    }

    public bool CanRun(string id)
    {
        if (id.Equals("demo-hold", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        lock (_gate)
        {
            return !IsBuiltIn(id) && _importedFactories.ContainsKey(id);
        }
    }

    public IReadOnlyList<StrategyParameter> Inputs(string id)
    {
        if (id.Equals("demo-hold", StringComparison.OrdinalIgnoreCase))
        {
            return new DemoHoldStrategy().Parameters;
        }

        lock (_gate)
        {
            if (IsBuiltIn(id) && _importedFactories.ContainsKey(id))
            {
                throw new InvalidOperationException(
                    $"Strategy id '{id}' is ambiguous. It matches a built-in profile and an import.");
            }

            if (_importedInputs.TryGetValue(id, out var inputs) && !IsBuiltIn(id))
            {
                return inputs;
            }

            if (IsBuiltIn(id))
            {
                throw new InvalidOperationException($"'{id}' is a saved MultiCharts profile and has no runnable inputs.");
            }
        }

        throw new KeyNotFoundException($"Unknown strategy '{id}'.");
    }

    public BacktestReport Run(string id, BacktestConfig config, IReadOnlyDictionary<string, double>? inputs = null)
    {
        ArgumentNullException.ThrowIfNull(config);
        config.EnsureValid();
        var values = inputs ?? new Dictionary<string, double>();
        var series = LoadSeries(id);
        var report = _engine.Run(CreateFactory(id)(values), series, config);
        ReplaceChart(id, report, series);
        return report;
    }

    public Func<IReadOnlyDictionary<string, double>, IStrategy> CreateFactory(string id)
    {
        if (id.Equals("demo-hold", StringComparison.OrdinalIgnoreCase))
        {
            return values => new DemoHoldStrategy(
                values.TryGetValue("exitBar", out var exit) ? exit : 12,
                values.TryGetValue("contracts", out var contracts) ? contracts : 1);
        }

        lock (_gate)
        {
            var builtIn = IsBuiltIn(id);
            var imported = _importedFactories.ContainsKey(id);
            if (builtIn && imported)
            {
                throw new InvalidOperationException(
                    $"Strategy id '{id}' is ambiguous. It matches a built-in profile and an import.");
            }

            if (imported)
            {
                return _importedFactories[id];
            }

            if (builtIn)
            {
                throw new InvalidOperationException(
                    $"'{id}' is shown from the MultiCharts trade list. Import a .txt, .el, or .pine study to re-run it on a selected bar source.");
            }
        }

        throw new KeyNotFoundException($"Unknown strategy '{id}'.");
    }

    public MultiDataSeries LoadSeries(string id)
    {
        if (_bars is not null && _bars.TryLoadSelection(id, out var selected))
        {
            return selected;
        }

        return DemoData();
    }

    public BacktestReport RerunNative(string id) => Run(id, new BacktestConfig());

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

        string uniqueId;
        StrategyChart chart;
        lock (_gate)
        {
            uniqueId = AllocateId(imported.StrategyId);
            chart = RunImported(uniqueId, imported.Name ?? uniqueId, imported.CreateStrategy, imported.CreateWithInputs);
            _imported.RemoveAll(existing => existing.Id.Equals(chart.Id, StringComparison.OrdinalIgnoreCase));
            _imported.Add(chart);
            _importedFactories[chart.Id] = imported.CreateWithInputs ?? (_ => imported.CreateStrategy());
            _importedInputs[chart.Id] = (imported.CreateWithInputs?.Invoke(new Dictionary<string, double>()) ?? imported.CreateStrategy()).Parameters;
        }

        if (uniqueId.Equals(imported.StrategyId, StringComparison.OrdinalIgnoreCase))
        {
            return imported;
        }

        var diagnostics = imported.Diagnostics.ToList();
        diagnostics.Add($"Imported id '{uniqueId}' because '{imported.StrategyId}' is already in the catalog.");
        return imported with { StrategyId = uniqueId, Diagnostics = diagnostics };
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
                demoReport.MaxDrawdown,
                demoReport.ClosedTradeNet,
                demoReport.OpenPositionProfit),
        };

        charts.Add(McChart("ob", "tx-14min-20241104-1114.csv"));
        charts.Add(McChart("tx-sx", "tx-5min-20241111.csv"));
        charts.Add(McChart("tx-ekel14", "tx-14min-20260109-0112.csv"));
        return charts;
    }

    private StrategyChart McChart(string id, string file)
    {
        var profile = McGoldenStrategyCatalog.Require(id);
        var closed = profile.ClosedTradeNetProfit ?? profile.FullReportNetProfit;
        var open = profile.OpenPositionProfit ?? 0d;
        var window = open != 0d || closed != profile.FullReportNetProfit
            ? "Chart window is one round-trip from the MultiCharts trade list. "
                + $"Full-report net {Money(profile.FullReportNetProfit)} includes the open position ({Money(open)}). "
                + $"Closed-trade net is {Money(closed)}. MC and PL2CS compare the closed-trade net."
            : "Chart window is one round-trip from the MultiCharts trade list. Net profit is the full report, not this window.";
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
            window,
            _library.File(file),
            _library.MarkersFor(profile.Name),
            Pair(_library.TradeLegs.Where(leg => leg.Strategy.Equals(profile.Name, StringComparison.OrdinalIgnoreCase)).ToArray()),
            ClosedTradeNet: closed,
            OpenPositionProfit: open);
    }

    private StrategyChart RunImported(string id, string name, Func<IStrategy> create, Func<IReadOnlyDictionary<string, double>, IStrategy>? withInputs)
    {
        var series = LoadSeries(id);
        var bars = series.Primary.Bars;
        var report = _engine.Run((withInputs ?? (_ => create()))(new Dictionary<string, double>()), series, new BacktestConfig());
        return new StrategyChart(
            id,
            name,
            series.Primary.Instrument.Symbol,
            series.Primary.Timeframe.Label,
            "imported",
            "Imported",
            "Imported study. The first pass uses the embedded 2024-10-29 TX day session unless a bar source is already selected.",
            report.NetProfit,
            report.TradeCount,
            ReportWindowNote(series, report),
            bars,
            report.Signals,
            report.Trades,
            report.WinRate,
            report.MaxDrawdown,
            report.ClosedTradeNet,
            report.OpenPositionProfit);
    }

    private MultiDataSeries DemoData()
    {
        var bars = _library.File("tx-5min-20241029.csv");
        return new MultiDataSeries(
        [
            new DataStream(1, Instrument.TaiwanIndexFutures, Timeframe.Minutes(5), bars, MaxBarsBack: 1),
        ]);
    }

    private bool IsBuiltIn(string id) =>
        _charts.Any(chart => chart.Id.Equals(id, StringComparison.OrdinalIgnoreCase));

    private string AllocateId(string requested)
    {
        var baseId = string.IsNullOrWhiteSpace(requested) ? "import" : requested.Trim();
        if (!IdTaken(baseId))
        {
            return baseId;
        }

        var stem = baseId + "-import";
        if (!IdTaken(stem))
        {
            return stem;
        }

        for (var n = 2; ; n++)
        {
            var candidate = stem + "-" + n.ToString(CultureInfo.InvariantCulture);
            if (!IdTaken(candidate))
            {
                return candidate;
            }
        }
    }

    private bool IdTaken(string id) =>
        IsBuiltIn(id)
        || _imported.Any(chart => chart.Id.Equals(id, StringComparison.OrdinalIgnoreCase))
        || _importedFactories.ContainsKey(id);

    private void ReplaceChart(string id, BacktestReport report, MultiDataSeries series)
    {
        lock (_gate)
        {
            var index = _charts.FindIndex(chart => chart.Id.Equals(id, StringComparison.OrdinalIgnoreCase));
            if (index >= 0)
            {
                _charts[index] = ApplyReport(_charts[index], report, series);
            }

            index = _imported.FindIndex(chart => chart.Id.Equals(id, StringComparison.OrdinalIgnoreCase));
            if (index >= 0)
            {
                _imported[index] = ApplyReport(_imported[index], report, series);
            }
        }
    }

    private static StrategyChart ApplyReport(StrategyChart chart, BacktestReport report, MultiDataSeries series) =>
        chart with
        {
            Symbol = series.Primary.Instrument.Symbol,
            Timeframe = series.Primary.Timeframe.Label,
            Bars = series.Primary.Bars,
            ReportedNetProfit = report.NetProfit,
            ReportedTradeCount = report.TradeCount,
            WindowNote = ReportWindowNote(series, report),
            Markers = report.Signals,
            Trades = report.Trades,
            WinRate = report.WinRate,
            MaxDrawdown = report.MaxDrawdown,
            ClosedTradeNet = report.ClosedTradeNet,
            OpenPositionProfit = report.OpenPositionProfit,
        };

    private static string ReportWindowNote(MultiDataSeries series, BacktestReport report)
    {
        var count = series.Primary.Bars.Count;
        var label = series.Primary.Timeframe.Label;
        if (report.OpenPositionProfit == 0d)
        {
            return $"Backtest on {count} {label} bars. Net profit is closed trades.";
        }

        return $"Backtest on {count} {label} bars. Closed-trade net is {Money(report.ClosedTradeNet)}. "
            + $"Open position is {Money(report.OpenPositionProfit)}. "
            + $"Net including the open position is {Money(report.NetIncludingOpen)}.";
    }

    private static string Money(double value) => value.ToString("N0", CultureInfo.InvariantCulture);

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
