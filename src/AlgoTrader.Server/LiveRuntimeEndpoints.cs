using AlgoTrader.Application.Abstractions;
using AlgoTrader.Application.Execution;
using AlgoTrader.Infrastructure.FubonNeo;
using AlgoTrader.Infrastructure.Market;
using AlgoTrader.Infrastructure.SampleData;
using AlgoTrader.Server.Hubs;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Options;

namespace AlgoTrader.Server;

public static class LiveRuntimeEndpoints
{
    public static void Map(IEndpointRouteBuilder app)
    {
        app.MapGet("/api/live/stream/status", (ILiveMarketStream stream) => Results.Ok(stream.Status));

        app.MapPost("/api/live/stream/start", async (LiveStreamStartDto body, ILiveMarketStream stream, IHubContext<LiveHub> hub) =>
        {
            var status = await stream.StartAsync(body.ToRequest()).ConfigureAwait(false);
            await hub.Clients.All.SendAsync("market", status).ConfigureAwait(false);
            return Results.Ok(status);
        });

        app.MapPost("/api/live/stream/stop", async (ILiveMarketStream stream, IHubContext<LiveHub> hub) =>
        {
            var status = await stream.StopAsync().ConfigureAwait(false);
            await hub.Clients.All.SendAsync("market", status).ConfigureAwait(false);
            return Results.Ok(status);
        });

        app.MapGet("/api/live/runner/status", (ILiveStrategyRunner runner) => Results.Ok(runner.Snapshot));

        app.MapPost("/api/live/runner/start", async (LiveRunnerStartDto body, ILiveStrategyRunner runner, IHubContext<LiveHub> hub) =>
        {
            var snapshot = await runner.StartAsync(body.ToRequest()).ConfigureAwait(false);
            await hub.Clients.All.SendAsync("runner", snapshot).ConfigureAwait(false);
            return Results.Ok(snapshot);
        });

        app.MapPost("/api/live/runner/stop", async (ILiveStrategyRunner runner, IHubContext<LiveHub> hub) =>
        {
            var snapshot = await runner.StopAsync().ConfigureAwait(false);
            await hub.Clients.All.SendAsync("runner", snapshot).ConfigureAwait(false);
            return Results.Ok(snapshot);
        });

        app.MapGet("/api/live/settings/{id}", (string id, ILiveStrategySettingsStore store) =>
        {
            if (string.IsNullOrWhiteSpace(id))
            {
                return Results.BadRequest(new { error = "需要策略。" });
            }

            return Results.Ok(store.Get(id));
        });
        app.MapPut("/api/live/settings/{id}", (string id, LiveStrategySettings body, ILiveStrategySettingsStore store, ITickLiveRunner runner) =>
        {
            var settings = body with { StrategyId = id };
            var issues = LiveStrategySettingsValidator.Validate(settings);
            if (issues.Count > 0)
            {
                return Results.BadRequest(new { error = "設定無法儲存。", issues });
            }

            var snapshot = runner.Snapshot;
            if (snapshot.Running && string.Equals(snapshot.StrategyId, id, StringComparison.OrdinalIgnoreCase))
            {
                return Results.Conflict(new { error = "策略執行中，請先停止後再變更設定。" });
            }

            return Results.Ok(store.Save(settings));
        });
        app.MapGet("/api/live/tick/status", (ITickLiveRunner runner) => Results.Ok(runner.Snapshot));
        app.MapGet("/api/live/trading-config", (LiveTradingOptions live, IOptions<FubonNeoOptions> fubon) =>
        {
            var valid = LiveTradingEnvironments.TryParse(live.Environment, out var environment);
            return Results.Ok(new
            {
                enabled = live.Enabled,
                environment = valid ? environment : live.Environment,
                environmentValid = valid,
                production = valid && LiveTradingEnvironments.IsProduction(environment),
                fubonMode = fubon.Value.Mode.ToString(),
                enforceTradingHours = live.EnforceTradingHours,
                flattenOnKill = live.FlattenOnKill,
            });
        });
        app.MapGet("/api/live/audit", (ILiveAuditLog audit, LiveTradingOptions options) =>
            Results.Ok(audit.Recent(options.AuditCapacity > 0 ? options.AuditCapacity : 2000)));
        app.MapPost("/api/live/tick/start", async (TickLiveStartDto body, ITickLiveRunner runner, IHubContext<LiveHub> hub, LiveTradingOptions options) =>
        {
            var request = body.ToRequest(options);
            var snapshot = await runner.StartAsync(request).ConfigureAwait(false);
            await hub.Clients.All.SendAsync("tick-live", snapshot).ConfigureAwait(false);
            return snapshot.Running ? Results.Ok(snapshot) : Results.BadRequest(snapshot);
        });
        app.MapPost("/api/live/tick/stop", async (ITickLiveRunner runner, IHubContext<LiveHub> hub) =>
        {
            var snapshot = await runner.StopAsync().ConfigureAwait(false);
            await hub.Clients.All.SendAsync("tick-live", snapshot).ConfigureAwait(false);
            return Results.Ok(snapshot);
        });
        app.MapPost("/api/live/kill", async (ITickLiveRunner runner, IHubContext<LiveHub> hub) =>
        {
            var snapshot = await runner.KillAsync().ConfigureAwait(false);
            await hub.Clients.All.SendAsync("tick-live", snapshot).ConfigureAwait(false);
            return Results.Ok(snapshot);
        });
    }

    private sealed record BarDto(string Time, double Open, double High, double Low, double Close, double Volume);

    private sealed record TickDto(string Time, double Price, double Size);

    private sealed record LiveStreamStartDto(string Symbol, bool ReplaySampleTicks)
    {
        public LiveStreamRequest ToRequest() => new(Symbol, ReplaySampleTicks);
    }

    private sealed record LiveRunnerStartDto(string StrategyId, string Symbol, bool IntrabarOrderGeneration, Dictionary<string, double>? Inputs)
    {
        public LiveRunnerStartRequest ToRequest() => new(StrategyId, Symbol, IntrabarOrderGeneration, Inputs);
    }

    private sealed record TickLiveStartDto(
        string StrategyId,
        string Symbol,
        string? Mode,
        string? Trigger,
        bool ConfirmLive,
        string? PineSource,
        List<TickDto>? Ticks = null,
        int PaceMs = 0,
        List<BarDto>? Warmup = null,
        int WarmupBars = 60,
        string? Replay = null,
        string? Csv = null,
        bool? FlattenOnKill = null,
        int OrderQuantity = 0,
        string? OrderType = null,
        string? TimeInForce = null,
        int SlippageTicks = 0,
        string? Session = null,
        bool? EnforceTradingHours = null,
        double DuplicateWindowSeconds = 1,
        int MaxOrderQuantity = 0,
        int MaxPosition = 0,
        int MaxOrdersPerMinute = 0,
        double MaxDailyLoss = 0,
        string? Account = null,
        string? StudySource = null)
    {
        public TickLiveStart ToRequest(LiveTradingOptions options)
        {
            IReadOnlyList<AlgoTrader.Domain.Market.Bar>? warmup = Warmup?
                .Select(bar => new AlgoTrader.Domain.Market.Bar(DateTimeOffset.Parse(bar.Time), bar.Open, bar.High, bar.Low, bar.Close, bar.Volume))
                .ToList();
            IReadOnlyList<AlgoTrader.Domain.Market.Tick>? ticks = Ticks?
                .Select(tick => new AlgoTrader.Domain.Market.Tick(DateTimeOffset.Parse(tick.Time), Symbol, tick.Price, tick.Size))
                .ToList();
            var replay = Replay ?? "";
            if (string.Equals(replay, "sample", StringComparison.OrdinalIgnoreCase) ||
                (string.Equals(Mode, "replay", StringComparison.OrdinalIgnoreCase) && string.IsNullOrWhiteSpace(replay)))
            {
                var warmupCount = warmup is { Count: > 0 } ? warmup.Count : Math.Clamp(WarmupBars, 0, 500);
                var sample = SampleTickReplay.TaiwanIndexDay(Symbol, warmupCount);
                warmup = sample.Warmup;
                ticks = sample.Ticks;
            }
            else if (!string.IsNullOrWhiteSpace(Csv))
            {
                ticks = TickCsvReader.Parse(Csv, Symbol);
            }

            var mode = Mode?.ToLowerInvariant() switch
            {
                "live" => TickRunMode.Live,
                _ => TickRunMode.Paper,
            };
            return new TickLiveStart(
                StrategyId,
                Symbol,
                mode,
                string.Equals(Trigger, "bar", StringComparison.OrdinalIgnoreCase) ? TickTrigger.BarClose : TickTrigger.Tick,
                ConfirmLive,
                PineSource,
                warmup,
                ticks,
                PaceMs,
                FlattenOnKill ?? options.FlattenOnKill,
                OrderQuantity,
                OrderType,
                TimeInForce,
                SlippageTicks,
                Session,
                EnforceTradingHours,
                DuplicateWindowSeconds,
                MaxOrderQuantity,
                MaxPosition,
                MaxOrdersPerMinute,
                MaxDailyLoss,
                Account,
                StudySource);
        }
    }
}