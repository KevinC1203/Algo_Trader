using System.Text.Json.Serialization;
using AlgoTrader.Application.Abstractions;
using AlgoTrader.Application.Charts;
using AlgoTrader.Application.Market;
using AlgoTrader.Application.PowerLanguage;
using AlgoTrader.Domain.Market;
using AlgoTrader.Infrastructure;
using AlgoTrader.Infrastructure.Monitoring;
using AlgoTrader.Server.Hubs;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.FileProviders;

namespace AlgoTrader.Server;

public sealed record StrategyImportBody(string? Name, string? Symbol, string? Timeframe, string? Language, string? FileName, string? Source);

public static class ServerHost
{
    public static WebApplication Build(string[] args)
    {
        var builder = WebApplication.CreateBuilder(args);
        LocalServerListenGuard.TryReplaceExistingListener(builder.Configuration);
        builder.Services.ConfigureHttpJsonOptions(options =>
        {
            options.SerializerOptions.Converters.Add(new JsonStringEnumConverter());
        });
        builder.Services.AddAlgoTraderInfrastructure(builder.Configuration);
        builder.Services.AddSignalR();
        builder.Services.AddHostedService<HeartbeatService>();
        builder.Services.AddHostedService<LiveStreamBroadcastService>();
        builder.Services.AddHostedService<PaperFillBridgeService>();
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
                phase = ProductInfo.Phase,
                version = ProductInfo.Version,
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
            StrategyImportRequest body;
            if (request.HasFormContentType)
            {
                var form = await request.ReadFormAsync();
                var file = form.Files.GetFile("file");
                if (file is null || file.Length == 0)
                {
                    return Results.BadRequest(new { error = "請選擇 .pine、.pla、.els、.el 或 .txt。", diagnostics = Array.Empty<string>() });
                }

                using var reader = new StreamReader(file.OpenReadStream());
                var content = await reader.ReadToEndAsync();
                body = new StrategyImportRequest(
                    file.FileName,
                    content,
                    form["name"].ToString(),
                    form["symbol"].ToString(),
                    form["timeframe"].ToString(),
                    form["language"].ToString());
            }
            else
            {
                var dto = await request.ReadFromJsonAsync<StrategyImportBody>();
                if (dto is null || string.IsNullOrWhiteSpace(dto.Source))
                {
                    return Results.BadRequest(new { error = "請貼上或上傳策略原文。", diagnostics = Array.Empty<string>() });
                }

                body = new StrategyImportRequest(dto.FileName ?? "", dto.Source, dto.Name, dto.Symbol, dto.Timeframe, dto.Language);
            }

            var imported = await catalog.ImportAsync(body);
            if (!imported.Success)
            {
                return Results.BadRequest(new
                {
                    error = imported.Diagnostics.FirstOrDefault() ?? "策略無法編譯。",
                    diagnostics = imported.Diagnostics,
                });
            }

            return Results.Ok(new { id = imported.StrategyId, name = imported.Name, diagnostics = imported.Diagnostics });
        });

        app.MapDelete("/api/strategies/{id}", (string id, IStrategyCatalog catalog) =>
        {
            if (catalog.TryDeleteImported(id))
            {
                return Results.Ok(new { id });
            }

            return catalog.List().Any(chart => chart.Id.Equals(id, StringComparison.OrdinalIgnoreCase))
                ? Results.BadRequest(new { error = "內建策略不能刪除。" })
                : Results.NotFound(new { error = "找不到策略。" });
        });

        ResearchEndpoints.Map(app);
        BarSourceEndpoints.Map(app);
        FubonSessionEndpoints.Map(app);
        LiveTradingEndpoints.Map(app);
        LiveRuntimeEndpoints.Map(app);
        app.MapHub<LiveHub>("/hubs/live");

        if (dist is null)
        {
            app.MapGet("/", () => Results.Content(
                FrontendFallbackPage.Html(ProductInfo.Phase, ProductInfo.Version),
                FrontendFallbackPage.MediaType));
        }

        // Static files are served above. This fallback must not swallow /api or the SignalR hub:
        // an unknown API path is a 404, and a client route is index.html.
        var spaRoot = dist;
        app.MapFallback(async context =>
        {
            var path = context.Request.Path;
            if (spaRoot is null || path.StartsWithSegments("/api") || path.StartsWithSegments("/hubs"))
            {
                context.Response.StatusCode = StatusCodes.Status404NotFound;
                await context.Response.WriteAsJsonAsync(new
                {
                    error = $"No route matches '{context.Request.Method} {path}'.",
                });
                return;
            }

            context.Response.ContentType = "text/html; charset=utf-8";
            await context.Response.SendFileAsync(Path.Combine(spaRoot, "index.html"), context.RequestAborted);
        });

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
        if (configuration.GetValue("Frontend:DisableDistDiscovery", false))
        {
            var bundled = Path.Combine(AppContext.BaseDirectory, "wwwroot");
            return File.Exists(Path.Combine(bundled, "index.html")) ? bundled : null;
        }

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
