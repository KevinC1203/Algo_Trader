using AlgoTrader.Application.Abstractions;
using AlgoTrader.Server.Hubs;
using Microsoft.AspNetCore.SignalR;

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

        app.MapGet("/api/live/tick/status", (ITickLiveRunner runner) => Results.Ok(runner.Snapshot));
        app.MapGet("/api/live/audit", (ILiveAuditLog audit) => Results.Ok(audit.Recent()));
        app.MapPost("/api/live/tick/start", async (TickLiveStartDto body, ITickLiveRunner runner, IHubContext<LiveHub> hub) =>
        {
            var snapshot = await runner.StartAsync(body.ToRequest()).ConfigureAwait(false);
            await hub.Clients.All.SendAsync("tick-live", snapshot).ConfigureAwait(false);
            return string.Equals(body.Mode, "live", StringComparison.OrdinalIgnoreCase) && !snapshot.Running
                ? Results.BadRequest(snapshot)
                : Results.Ok(snapshot);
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

    private sealed record LiveStreamStartDto(string Symbol, bool ReplaySampleTicks)
    {
        public LiveStreamRequest ToRequest() => new(Symbol, ReplaySampleTicks);
    }

    private sealed record LiveRunnerStartDto(string StrategyId, string Symbol, bool IntrabarOrderGeneration, Dictionary<string, double>? Inputs)
    {
        public LiveRunnerStartRequest ToRequest() => new(StrategyId, Symbol, IntrabarOrderGeneration, Inputs);
    }

    private sealed record TickLiveStartDto(string StrategyId, string Symbol, string? Mode, string? Trigger, bool ConfirmLive, string? PineSource)
    {
        public TickLiveStart ToRequest() => new(
            StrategyId,
            Symbol,
            string.Equals(Mode, "live", StringComparison.OrdinalIgnoreCase) ? TickRunMode.Live : TickRunMode.Paper,
            string.Equals(Trigger, "bar", StringComparison.OrdinalIgnoreCase) ? TickTrigger.BarClose : TickTrigger.Tick,
            ConfirmLive,
            PineSource,
            null);
    }
}