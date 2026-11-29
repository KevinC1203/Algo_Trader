using AlgoTrader.Application.Abstractions;
using AlgoTrader.Server.Hubs;
using Microsoft.AspNetCore.SignalR;

namespace AlgoTrader.Server;

/// <summary>Pushes live market ticks, books, and runner status to SignalR clients.</summary>
public sealed class LiveStreamBroadcastService : IHostedService
{
    private readonly ILiveMarketStream _stream;
    private readonly ILiveStrategyRunner _runner;
    private readonly IHubContext<LiveHub> _hub;

    public LiveStreamBroadcastService(ILiveMarketStream stream, ILiveStrategyRunner runner, IHubContext<LiveHub> hub)
    {
        _stream = stream;
        _runner = runner;
        _hub = hub;
    }

    public Task StartAsync(CancellationToken cancellationToken)
    {
        _stream.EventReceived += OnMarket;
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        _stream.EventReceived -= OnMarket;
        return Task.CompletedTask;
    }

    private void OnMarket(LiveMarketEvent evt)
    {
        _ = _hub.Clients.All.SendAsync("market-event", new
        {
            kind = evt.Kind.ToString(),
            symbol = evt.Symbol,
            time = evt.Time,
            price = evt.Tick?.Price ?? evt.Bar?.Close,
            detail = evt.Detail,
        });
    }
}