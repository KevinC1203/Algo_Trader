using AlgoTrader.Application.Abstractions;
using AlgoTrader.Server.Hubs;
using Microsoft.AspNetCore.SignalR;

namespace AlgoTrader.Server;

/// <summary>Feeds paper fills from trade prints into the live coordinator.</summary>
public sealed class PaperFillBridgeService : IHostedService
{
    private readonly ILiveMarketStream _stream;
    private readonly IPaperFillSimulator _paper;
    private readonly ILiveTradingCoordinator _trading;
    private readonly IHubContext<LiveHub> _hub;

    public PaperFillBridgeService(
        ILiveMarketStream stream,
        IPaperFillSimulator paper,
        ILiveTradingCoordinator trading,
        IHubContext<LiveHub> hub)
    {
        _stream = stream;
        _paper = paper;
        _trading = trading;
        _hub = hub;
    }

    public Task StartAsync(CancellationToken cancellationToken)
    {
        _stream.EventReceived += OnEvent;
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        _stream.EventReceived -= OnEvent;
        return Task.CompletedTask;
    }

    private void OnEvent(LiveMarketEvent evt)
    {
        if (evt.Kind != LiveMarketEventKind.Tick || evt.Tick is null)
        {
            return;
        }

        var events = _paper.OnTradePrint(evt.Tick.Price, evt.Tick.Timestamp);
        if (events.Count == 0)
        {
            return;
        }

        foreach (var broker in events)
        {
            _trading.OnBrokerEvent(broker);
        }

        var snapshot = _trading.Snapshot;
        _ = _hub.Clients.All.SendAsync("live", snapshot);
    }
}