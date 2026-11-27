using System.Text.Json.Serialization;
using AlgoTrader.Application.Abstractions;
using AlgoTrader.Application.Charts;
using AlgoTrader.Application.Market;
using AlgoTrader.Domain.Market;
using AlgoTrader.Infrastructure;
using AlgoTrader.Infrastructure.Monitoring;
using AlgoTrader.Server.Hubs;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.FileProviders;

namespace AlgoTrader.Server;

public static class ServerHost
{
    public static WebApplication Build(string[] args)
    {
        var builder = WebApplication.CreateBuilder(args);
        builder.Services.ConfigureHttpJsonOptions(options =>
        {
            options.SerializerOptions.Converters.Add(new JsonStringEnumConverter());
        });
        builder.Services.AddAlgoTraderInfrastructure(builder.Configuration);
        builder.Services.AddSignalR();
        builder.Services.AddHostedService<HeartbeatService>();
        builder.Services.AddCors(options =>
        {
            options.AddDefaultPolicy(policy =>
                policy.WithOrigins("http://127.0.0.1:5173", "http://localhost:5173")
                    .AllowAnyHeader()
                    .AllowAnyMethod()
                    .AllowCredentials());
        });

        var app = builder.Build();
        app.Services.SeedSampleBars();
        app.UseCors();
        app.UseMiddleware<ReadOnlyMonitoringMiddleware>();

        var dist = ResolveDist(builder.Configuration);
        if (dist is not null)
        {
            var files = new PhysicalFileProvider(dist);
            app.UseDefaultFiles(new DefaultFilesOptions { FileProvider = files });
            app.UseStaticFiles(new StaticFileOptions { FileProvider = files });
        }

        app.MapGet("/api/health", async (IMarketDataProvider market, IMonitorAccessPolicy policy, HttpContext http, IConfiguration config) =>
        {
            var health = await market.GetHealthAsync(http.RequestAborted);
            return Results.Ok(new
            {
                name = "AlgoTrader",
                phase = 0,
                market = health,
                readOnly = IsReadOnly(policy, config, http),
            });
        });

        app.MapGet("/api/session", (IMonitorAccessPolicy policy, IConfiguration config, HttpContext http) =>
            Results.Ok(new { readOnly = IsReadOnly(policy, config, http) }));

        app.MapGet("/api/market/smoke", async (FubonConnectivitySmoke smoke, CancellationToken cancellationToken) =>
            Results.Ok(await smoke.RunAsync(cancellationToken: cancellationToken)));

        app.MapGet("/api/market/bars", (string symbol, string transform, int interval, int? reversal, ChartSeriesBuilder charts) =>
        {
            if (!Enum.TryParse<ChartTransformType>(transform, ignoreCase: true, out var kind))
            {
                return Results.BadRequest(new { error = $"Unknown bar transform '{transform}'." });
            }

            try
            {
                var series = charts.Build(new ChartSeriesRequest(symbol, kind, interval, Reversal: reversal ?? 3));
                return Results.Ok(new
                {
                    approximatedFromMinuteBars = series.ApproximatedFromMinuteBars,
                    bars = series.Bars.Select(ApiMaps.Bar),
                });
            }
            catch (ArgumentException ex)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
        });

        app.MapGet("/api/strategies", (IStrategyCatalog catalog) =>
            Results.Ok(catalog.List().Select(StrategySummary.From)));

        app.MapGet("/api/strategies/{id}", (string id, IStrategyCatalog catalog) =>
            Find(id, catalog, chart => Results.Ok(StrategyDetails.From(chart))));

        app.MapGet("/api/strategies/{id}/bars", (string id, IStrategyCatalog catalog) =>
            Find(id, catalog, chart => Results.Ok(chart.Bars.Select(ApiMaps.Bar))));

        app.MapGet("/api/strategies/{id}/signals", (string id, IStrategyCatalog catalog) =>
            Find(id, catalog, chart => Results.Ok(chart.Markers.Select(ApiMaps.Marker))));

        app.MapPost("/api/strategies/import", async (HttpRequest request, IStrategyCatalog catalog) =>
        {
            if (!request.HasFormContentType)
            {
                return Results.BadRequest(new { error = "Send the study as multipart form data." });
            }

            var form = await request.ReadFormAsync();
            var file = form.Files.GetFile("file");
            if (file is null || file.Length == 0)
            {
                return Results.BadRequest(new { error = "Choose a .txt, .el, or .pine file." });
            }

            using var reader = new StreamReader(file.OpenReadStream());
            var content = await reader.ReadToEndAsync();
            var imported = await catalog.ImportAsync(new AlgoTrader.Application.PowerLanguage.StrategyImportRequest(file.FileName, content));
            if (!imported.Success)
            {
                return Results.BadRequest(new { error = string.Join(" ", imported.Diagnostics) });
            }

            return Results.Ok(new { id = imported.StrategyId, name = imported.Name, diagnostics = imported.Diagnostics });
        });

        app.MapPost("/api/backtests", async (BacktestBody body, IStrategyCatalog catalog, IHubContext<LiveHub> hub) =>
        {
            try
            {
                var report = catalog.RerunNative(body.StrategyId);
                var chart = catalog.Get(body.StrategyId);
                await hub.Clients.Group(chart.Id).SendAsync("backtest", new
                {
                    strategyId = chart.Id,
                    netProfit = report.NetProfit,
                    trades = report.TradeCount,
                });
                return Results.Ok(new
                {
                    strategyId = chart.Id,
                    netProfit = report.NetProfit,
                    trades = report.TradeCount,
                    markers = report.Signals.Select(ApiMaps.Marker),
                });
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

        app.MapHub<LiveHub>("/hubs/live");

        if (dist is not null)
        {
            app.MapFallbackToFile("index.html", new StaticFileOptions { FileProvider = new PhysicalFileProvider(dist) });
        }
        else
        {
            app.MapGet("/", () => Results.Ok(new
            {
                name = "AlgoTrader",
                phase = 0,
                ui = "Frontend dist was not found. Run the Vite dev server in src/web or build it and set Frontend:DistPath.",
            }));
        }

        return app;
    }

    private static IResult Find(string id, IStrategyCatalog catalog, Func<StrategyChart, IResult> ok)
    {
        try
        {
            return ok(catalog.Get(id));
        }
        catch (KeyNotFoundException ex)
        {
            return Results.NotFound(new { error = ex.Message });
        }
    }

    private static bool IsReadOnly(IMonitorAccessPolicy policy, IConfiguration config, HttpContext http)
    {
        var headers = http.Request.Headers.ToDictionary(h => h.Key, h => h.Value.ToString(), StringComparer.OrdinalIgnoreCase);
        var force = config.GetValue("Monitoring:ForceReadOnly", false);
        return policy.IsReadOnly(new MonitorAccessContext(http.Request.Method, http.Request.Path, headers, force));
    }

    private static string? ResolveDist(IConfiguration configuration)
    {
        var configured = configuration["Frontend:DistPath"];
        if (!string.IsNullOrWhiteSpace(configured) && File.Exists(Path.Combine(configured, "index.html")))
        {
            return Path.GetFullPath(configured);
        }

        foreach (var seed in new[] { Directory.GetCurrentDirectory(), AppContext.BaseDirectory })
        {
            var dir = new DirectoryInfo(Path.GetFullPath(seed));
            for (var hop = 0; hop < 8 && dir is not null; hop++, dir = dir.Parent)
            {
                var candidate = Path.Combine(dir.FullName, "src", "web", "dist");
                if (File.Exists(Path.Combine(candidate, "index.html")))
                {
                    return candidate;
                }
            }
        }

        var wwwroot = Path.Combine(AppContext.BaseDirectory, "wwwroot");
        return File.Exists(Path.Combine(wwwroot, "index.html")) ? wwwroot : null;
    }
}

public sealed record BacktestBody(string StrategyId);
