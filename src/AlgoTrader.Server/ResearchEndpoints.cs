using AlgoTrader.Application.Abstractions;
using AlgoTrader.Application.Charts;
using AlgoTrader.Application.Research;
using AlgoTrader.Domain.Backtest;
using AlgoTrader.Server.Hubs;
using Microsoft.AspNetCore.SignalR;

namespace AlgoTrader.Server;

public sealed class StudySettingsDto
{
    public double CommissionPerSide { get; set; }

    public double TransactionTaxRate { get; set; }

    public double SlippagePoints { get; set; }

    public double InitialCapital { get; set; } = 100_000;

    public bool IntrabarOrderGeneration { get; set; }

    public int MaxEntriesPerDirection { get; set; } = 1;

    public string Session { get; set; } = "taiwan-index";

    public StudySettings ToSettings() => new(
        CommissionPerSide,
        TransactionTaxRate,
        SlippagePoints,
        InitialCapital,
        IntrabarOrderGeneration,
        MaxEntriesPerDirection,
        string.IsNullOrWhiteSpace(Session) ? "taiwan-index" : Session);
}

public sealed class InputSpecDto
{
    public string Name { get; set; } = "";

    public string Mode { get; set; } = "fixed";

    public double? Value { get; set; }

    public double? Start { get; set; }

    public double? End { get; set; }

    public double? Step { get; set; }

    public InputSpec ToSpec() => new(Name, Mode, Value, Start, End, Step);
}

public sealed class BacktestRequestDto
{
    public string StrategyId { get; set; } = "";

    public StudySettingsDto? Settings { get; set; }

    public Dictionary<string, double>? Inputs { get; set; }

    /// <summary>Bar source id. Empty clears the selection. Null leaves the current selection.</summary>
    public string? BarSourceId { get; set; }
}

public sealed class ResearchRequestDto
{
    public string StrategyId { get; set; } = "";

    public StudySettingsDto? Settings { get; set; }

    public List<InputSpecDto>? Inputs { get; set; }

    public string Method { get; set; } = "grid";

    public string Objective { get; set; } = "NetProfit";

    public int Population { get; set; } = 16;

    public int Generations { get; set; } = 8;

    public int Seed { get; set; } = 1;

    public bool WalkForward { get; set; }

    public string WalkStyle { get; set; } = "Rolling";

    public int InSampleMonths { get; set; } = 24;

    public int OutSampleMonths { get; set; } = 6;

    public int StepMonths { get; set; } = 6;

    public int MonteCarloPaths { get; set; }

    public List<double>? StressMultipliers { get; set; }

    /// <summary>Bar source id. Empty clears the selection. Null leaves the current selection.</summary>
    public string? BarSourceId { get; set; }
}

public static class ResearchEndpoints
{
    public static void Map(WebApplication app)
    {
        app.MapGet("/api/strategies/{id}/inputs", (string id, IStrategyCatalog catalog) =>
        {
            try
            {
                return Results.Ok(new
                {
                    runnable = catalog.CanRun(id),
                    inputs = catalog.Inputs(id).Select(input => new
                    {
                        name = input.Name,
                        value = input.Value,
                        min = input.Min,
                        max = input.Max,
                        step = input.Step,
                    }),
                });
            }
            catch (InvalidOperationException ex)
            {
                return Results.Conflict(new { error = ex.Message, runnable = false, inputs = Array.Empty<object>() });
            }
            catch (KeyNotFoundException ex)
            {
                return Results.NotFound(new { error = ex.Message });
            }
        });

        app.MapPost("/api/backtests", (BacktestRequestDto body, IStrategyCatalog catalog, IBacktestBarLibrary bars, IHubContext<LiveHub> hub) =>
        {
            try
            {
                ApplyBarSource(body.StrategyId, body.BarSourceId, catalog, bars);
                var settings = (body.Settings ?? new StudySettingsDto()).ToSettings();
                settings.Validate();
                var report = catalog.Run(body.StrategyId, settings.ToBacktestConfig(), body.Inputs);
                _ = hub.Clients.Group(body.StrategyId).SendAsync("backtest", new
                {
                    strategyId = body.StrategyId,
                    netProfit = report.NetProfit,
                    trades = report.TradeCount,
                });
                return Results.Ok(ReportBody(body.StrategyId, report));
            }
            catch (ArgumentException ex)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
            catch (KeyNotFoundException ex)
            {
                return Results.NotFound(new { error = ex.Message });
            }
            catch (InvalidOperationException ex)
            {
                return Results.Conflict(new { error = ex.Message });
            }
        });

        app.MapPost("/api/research/run", async (ResearchRequestDto body, IStrategyCatalog catalog, IBacktestBarLibrary bars, StudyOptimizer optimizer, IHubContext<LiveHub> hub, HttpContext http) =>
        {
            try
            {
                ApplyBarSource(body.StrategyId, body.BarSourceId, catalog, bars);
                var settings = (body.Settings ?? new StudySettingsDto()).ToSettings();
                settings.Validate();
                var specs = (body.Inputs ?? []).Select(input => input.ToSpec()).ToArray();
                var total = InputGrid.Count(specs);
                var completed = 0;
                var progress = new Progress<int>(done =>
                {
                    completed = done;
                    _ = hub.Clients.All.SendAsync("research", new
                    {
                        strategyId = body.StrategyId,
                        completed = done,
                        total,
                    });
                });
                var result = await Task.Run(
                    () => optimizer.Run(
                        catalog.CreateFactory(body.StrategyId),
                        catalog.LoadSeries(body.StrategyId),
                        settings.ToBacktestConfig(),
                        specs,
                        body.Method,
                        body.Objective,
                        body.Population,
                        body.Generations,
                        body.Seed,
                        body.WalkForward,
                        body.WalkStyle,
                        body.InSampleMonths,
                        body.OutSampleMonths,
                        body.StepMonths,
                        body.MonteCarloPaths,
                        body.StressMultipliers ?? [],
                        progress,
                        http.RequestAborted),
                    http.RequestAborted);
                return Results.Ok(new
                {
                    combinations = result.Combinations,
                    elapsedMs = result.ElapsedMilliseconds,
                    objective = result.Objective,
                    best = result.Best is null ? null : Trial(result.Best),
                    trials = result.Trials.Select(Trial),
                    heatmap = new
                    {
                        x = result.Heatmap.XName,
                        y = result.Heatmap.YName,
                        cells = result.Heatmap.Cells.Select(cell => new { x = cell.X, y = cell.Y, score = cell.Score }),
                    },
                    walkForward = new
                    {
                        efficiency = result.WalkForwardEfficiency,
                        consistency = result.Consistency,
                        windows = result.WalkForward.Select(row => new
                        {
                            index = row.Index,
                            inSampleNet = row.InSampleNet,
                            outSampleNet = row.OutSampleNet,
                            parameters = row.Parameters,
                        }),
                        equity = result.StitchedEquity.Select(point => new { time = point.Time.ToUnixTimeSeconds(), equity = point.Equity }),
                    },
                    monteCarlo = result.MonteCarlo is null ? null : new
                    {
                        paths = result.MonteCarlo.Paths,
                        medianDrawdown = result.MonteCarlo.MedianDrawdown,
                        percentile5 = result.MonteCarlo.Percentile5,
                        percentile95 = result.MonteCarlo.Percentile95,
                    },
                    stress = result.Stress.Select(row => new { name = row.Name, netProfit = row.NetProfit, extraCost = row.ExtraCost }),
                    completed,
                });
            }
            catch (OperationCanceledException)
            {
                return Results.StatusCode(StatusCodes.Status499ClientClosedRequest);
            }
            catch (ArgumentException ex)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
            catch (KeyNotFoundException ex)
            {
                return Results.NotFound(new { error = ex.Message });
            }
            catch (InvalidOperationException ex)
            {
                return Results.Conflict(new { error = ex.Message });
            }
        });
    }

    private static void ApplyBarSource(string strategyId, string? barSourceId, IStrategyCatalog catalog, IBacktestBarLibrary bars)
    {
        _ = catalog.Get(strategyId);
        if (barSourceId is null)
        {
            return;
        }

        bars.Select(strategyId, string.IsNullOrWhiteSpace(barSourceId) ? null : barSourceId);
    }

    private static object ReportBody(string strategyId, BacktestReport report) => new
    {
        strategyId,
        netProfit = report.NetProfit,
        closedTradeNet = report.ClosedTradeNet,
        openPositionProfit = report.OpenPositionProfit,
        netIncludingOpen = report.NetIncludingOpen,
        maxDrawdown = report.MaxDrawdown,
        winRate = report.WinRate,
        trades = report.TradeCount,
        tradeList = report.Trades.Select(ApiMaps.Trade),
        markers = report.Signals.Select(ApiMaps.Marker),
    };

    private static object Trial(TrialRow row) => new
    {
        parameters = row.Parameters,
        netProfit = row.NetProfit,
        maxDrawdown = row.MaxDrawdown,
        score = row.Score,
        tradeCount = row.TradeCount,
    };
}
