using AlgoTrader.Application.Charts;
using Microsoft.AspNetCore.SignalR;

namespace AlgoTrader.Server.Hubs;

public sealed class LiveHub : Hub
{
    private readonly IStrategyCatalog _catalog;

    public LiveHub(IStrategyCatalog catalog)
    {
        _catalog = catalog;
    }

    public override async Task OnConnectedAsync()
    {
        await Clients.Caller.SendAsync("heartbeat", DateTimeOffset.UtcNow);
        await base.OnConnectedAsync();
    }

    public async Task Subscribe(string strategyId)
    {
        var chart = _catalog.Get(strategyId);
        await Groups.AddToGroupAsync(Context.ConnectionId, chart.Id);
        var http = Context.GetHttpContext();
        var readOnly = http?.Items.TryGetValue("AlgoTrader.ReadOnly", out var flag) == true && flag is true;
        await Clients.Caller.SendAsync("strategy", new
        {
            id = chart.Id,
            name = chart.Name,
            status = chart.Status,
            netProfit = chart.ReportedNetProfit,
            closedTradeNet = chart.ClosedTradeNet,
            openPositionProfit = chart.OpenPositionProfit,
            netIncludingOpen = chart.NetIncludingOpen,
            readOnly,
        });
    }
}

public sealed class HeartbeatService : BackgroundService
{
    private readonly IHubContext<LiveHub> _hub;

    public HeartbeatService(IHubContext<LiveHub> hub)
    {
        _hub = hub;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            await Task.Delay(TimeSpan.FromSeconds(15), stoppingToken);
            await _hub.Clients.All.SendAsync("heartbeat", DateTimeOffset.UtcNow, stoppingToken);
        }
    }
}
