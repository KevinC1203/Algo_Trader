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
    }

    private sealed record LiveStreamStartDto(string Symbol, bool ReplaySampleTicks)
    {
        public LiveStreamRequest ToRequest() => new(Symbol, ReplaySampleTicks);
    }

    private sealed record LiveRunnerStartDto(string StrategyId, string Symbol, bool IntrabarOrderGeneration, Dictionary<string, double>? Inputs)
    {
        public LiveRunnerStartRequest ToRequest() => new(StrategyId, Symbol, IntrabarOrderGeneration, Inputs);
    }
}