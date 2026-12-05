using AlgoTrader.Application.Abstractions;
using AlgoTrader.Application.Backtesting;
using AlgoTrader.Application.Charts;
using AlgoTrader.Application.Market;
using AlgoTrader.Application.PowerLanguage;
using AlgoTrader.Application.Strategies;
using AlgoTrader.Domain.Backtest;
using AlgoTrader.Domain.Market;
using AlgoTrader.Domain.Sessions;
using AlgoTrader.Domain.Trading;

namespace AlgoTrader.Infrastructure.SampleData;

public sealed class SampleStrategyCatalog : IStrategyCatalog
{
    private readonly IBacktestEngine _engine;
    private readonly SampleMarketLibrary _library;
    private readonly IReadOnlyList<IStrategyImporter> _importers;
    private readonly List<StrategyChart> _charts;
    private readonly List<StrategyChart> _imported = [];
    private readonly Dictionary<string, Func<IReadOnlyDictionary<string, double>, IStrategy>> _importedFactories = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, IReadOnlyList<StrategyParameter>> _importedInputs = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _pineSources = new(StringComparer.OrdinalIgnoreCase);
    private readonly Lock _gate = new();

    public SampleStrategyCatalog(IBacktestEngine engine, SampleMarketLibrary library, IEnumerable<IStrategyImporter> importers)
    {
        _engine = engine;
        _library = library;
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
            return _charts.Concat(_imported).FirstOrDefault(c => c.Id.Equals(id, StringComparison.OrdinalIgnoreCase))
                ?? throw new KeyNotFoundException($"Unknown strategy '{id}'.");
        }
    }

    public bool CanRun(string id) =>
        id.Equals("demo-hold", StringComparison.OrdinalIgnoreCase) || HasFactory(id);

    public IReadOnlyList<StrategyParameter> Inputs(string id)
    {
        if (id.Equals("demo-hold", StringComparison.OrdinalIgnoreCase))
        {
            return new DemoHoldStrategy().Parameters;
        }

        lock (_gate)
        {
            if (_importedInputs.TryGetValue(id, out var inputs))
            {
                return inputs;
            }
        }

        if (CanRun(id))
        {
            return [];
        }

        throw new InvalidOperationException($"'{id}' is a saved MultiCharts profile and has no runnable inputs.");
    }

    public BacktestReport Run(string id, BacktestConfig config, IReadOnlyDictionary<string, double>? inputs = null)
    {
        ArgumentNullException.ThrowIfNull(config);
        config.EnsureValid();
        var values = inputs ?? new Dictionary<string, double>();
        var report = _engine.Run(CreateFactory(id)(values), LoadSeries(id), config);
        ReplaceChart(id, report);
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
            if (_importedFactories.TryGetValue(id, out var create))
            {
                return create;
            }
        }

        throw new InvalidOperationException(
            $"'{id}' is shown from the MultiCharts trade list. Import a .txt, .el, or .pine study to re-run it on the sample session.");
    }

    public MultiDataSeries LoadSeries(string id)
    {
        _ = id;
        return DemoData();
    }

    public BacktestReport RerunNative(string id) => Run(id, new BacktestConfig());

    public bool TryGetPineSource(string strategyId, out string source)
    {
        lock (_gate)
        {
            return _pineSources.TryGetValue(strategyId, out source!);
        }
    }

    public void RememberPineSource(string strategyId, string source)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(strategyId);
        ArgumentNullException.ThrowIfNull(source);
        lock (_gate)
        {
            _pineSources[strategyId] = source;
        }
    }

    public async Task<StrategyImportResult> ImportAsync(StrategyImportRequest request, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(request.Content))
        {
            return StrategyImportResult.Failed(["請貼上或上傳策略原文。"]);
        }

        var fileName = StrategyImportNames.ResolveFileName(request.FileName, request.Language, request.Content);
        var normalized = request with { FileName = fileName };
        var importer = _importers.FirstOrDefault(candidate => candidate.CanImport(fileName));
        if (importer is null)
        {
            return StrategyImportResult.Failed([$"沒有匯入器接受 '{fileName}'。請用 .pine、.pla、.els、.el 或 .txt。"]);
        }

        var imported = await importer.ImportAsync(normalized, cancellationToken);
        if (!imported.Success || imported.CreateStrategy is null || imported.StrategyId is null)
        {
            return imported;
        }

        var id = string.IsNullOrWhiteSpace(request.Name) ? imported.StrategyId : StrategyImportNames.Slug(request.Name);
        var displayName = string.IsNullOrWhiteSpace(request.Name) ? imported.Name ?? id : request.Name.Trim();
        var chart = RunImported(
            id,
            displayName,
            imported.CreateStrategy,
            imported.CreateWithInputs,
            request.Symbol,
            request.Timeframe,
            fileName.EndsWith(".pine", StringComparison.OrdinalIgnoreCase));
        if (fileName.EndsWith(".pine", StringComparison.OrdinalIgnoreCase))
        {
            RememberPineSource(chart.Id, request.Content);
        }

        lock (_gate)
        {
            _imported.RemoveAll(existing => existing.Id.Equals(chart.Id, StringComparison.OrdinalIgnoreCase));
            _imported.Add(chart);
            _importedFactories[chart.Id] = imported.CreateWithInputs ?? (_ => imported.CreateStrategy());
            _importedInputs[chart.Id] = (imported.CreateWithInputs?.Invoke(new Dictionary<string, double>()) ?? imported.CreateStrategy()).Parameters;
        }

        return imported with { StrategyId = chart.Id, Name = chart.Name };
    }

    public bool TryDeleteImported(string strategyId)
    {
        if (string.IsNullOrWhiteSpace(strategyId))
        {
            return false;
        }

        lock (_gate)
        {
            var key = _importedFactories.Keys.FirstOrDefault(item => item.Equals(strategyId, StringComparison.OrdinalIgnoreCase));
            if (key is null)
            {
                return false;
            }

            _imported.RemoveAll(chart => chart.Id.Equals(key, StringComparison.OrdinalIgnoreCase));
            _importedFactories.Remove(key);
            _importedInputs.Remove(key);
            _pineSources.Remove(key);
            return true;
        }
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

    private StrategyChart RunImported(
        string id,
        string name,
        Func<IStrategy> create,
        Func<IReadOnlyDictionary<string, double>, IStrategy>? withInputs,
        string? symbol,
        string? timeframe,
        bool pine)
    {
        var (bars, minutes) = ImportedSeries(timeframe);
        var series = new MultiDataSeries(
        [
            new DataStream(1, Instrument.TaiwanIndexFutures, Timeframe.Minutes(minutes), bars, MaxBarsBack: 1),
        ]);
        var report = _engine.Run((withInputs ?? (_ => create()))(new Dictionary<string, double>()), series, new BacktestConfig());
        var displaySymbol = string.IsNullOrWhiteSpace(symbol) ? SampleMarketLibrary.Symbol : symbol.Trim();
        var displayTime = $"{minutes} min";
        return new StrategyChart(
            id,
            name,
            displaySymbol,
            displayTime,
            "imported",
            "Imported",
            $"{name}，{displaySymbol} {displayTime}。回測使用內建 TX 日盤樣本。",
            report.NetProfit,
            report.TradeCount,
            pine
                ? "Pine study backtested on the sample session."
                : "PowerLanguage study backtested on the sample session.",
            bars,
            report.Signals,
            report.Trades,
            report.WinRate,
            report.MaxDrawdown);
    }

    private static (IReadOnlyList<Bar> Bars, int Minutes) ImportedSeries(string? timeframe)
    {
        var minutes = 1;
        if (!string.IsNullOrWhiteSpace(timeframe))
        {
            var digits = new string(timeframe.Where(char.IsDigit).ToArray());
            if (int.TryParse(digits, out var parsed) && parsed > 0)
            {
                minutes = parsed;
            }
        }

        var oneMinute = SampleMarketLibrary.BuildTaiwanIndexOneMinute(new DateOnly(2024, 10, 29));
        if (minutes <= 1)
        {
            return (oneMinute, 1);
        }

        var aggregated = new BarAggregator().AggregateSessionMinutes(oneMinute, minutes, TradingSession.TaiwanIndexFutures);
        return (aggregated.Count > 0 ? aggregated : oneMinute, aggregated.Count > 0 ? minutes : 1);
    }

    private MultiDataSeries DemoData()
    {
        var bars = _library.File("tx-5min-20241029.csv");
        return new MultiDataSeries(
        [
            new DataStream(1, Instrument.TaiwanIndexFutures, Timeframe.Minutes(5), bars, MaxBarsBack: 1),
        ]);
    }

    private bool HasFactory(string id)
    {
        lock (_gate)
        {
            return _importedFactories.ContainsKey(id);
        }
    }

    private void ReplaceChart(string id, BacktestReport report)
    {
        lock (_gate)
        {
            var index = _charts.FindIndex(chart => chart.Id.Equals(id, StringComparison.OrdinalIgnoreCase));
            if (index >= 0)
            {
                var chart = _charts[index];
                _charts[index] = chart with
                {
                    ReportedNetProfit = report.NetProfit,
                    ReportedTradeCount = report.TradeCount,
                    Markers = report.Signals,
                    Trades = report.Trades,
                    WinRate = report.WinRate,
                    MaxDrawdown = report.MaxDrawdown,
                };
            }

            index = _imported.FindIndex(chart => chart.Id.Equals(id, StringComparison.OrdinalIgnoreCase));
            if (index >= 0)
            {
                var chart = _imported[index];
                _imported[index] = chart with
                {
                    ReportedNetProfit = report.NetProfit,
                    ReportedTradeCount = report.TradeCount,
                    Markers = report.Signals,
                    Trades = report.Trades,
                    WinRate = report.WinRate,
                    MaxDrawdown = report.MaxDrawdown,
                };
            }
        }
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
