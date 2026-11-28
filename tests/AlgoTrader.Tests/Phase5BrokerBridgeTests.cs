using AlgoTrader.Application.Abstractions;
using AlgoTrader.Domain.Trading;
using AlgoTrader.Infrastructure.Execution;
using AlgoTrader.Infrastructure.Notifications;
using Microsoft.Extensions.Options;

namespace AlgoTrader.Tests;

public class Phase5BrokerBridgeTests
{
    [Fact]
    public async Task Paper_fill_simulator_fills_touchable_limits_on_print()
    {
        var broker = new InMemoryOrderExecutionService();
        var paper = new PaperFillSimulator(broker);
        var order = new Order("AT-1", "LE", OrderAction.Buy, OrderType.Limit, OrderTiming.NextBar, 1, 23_100, 0, DateTimeOffset.UtcNow);
        await broker.SubmitAsync(order);
        var events = paper.OnTradePrint(23_100, DateTimeOffset.UtcNow);
        Assert.Single(events);
        Assert.Equal(BrokerEventKind.Filled, events[0].Kind);
        Assert.Empty(broker.OpenOrders);
        Assert.Single(broker.RecentFills);
    }

    [Fact]
    public async Task Telegram_skips_network_when_disabled()
    {
        var telegram = new TelegramNotificationService(Options.Create(new TelegramOptions()));
        await telegram.NotifyAsync(new Notification("t", "b", DateTimeOffset.UtcNow, "info"));
        Assert.False(telegram.LastSendAttempted);
        Assert.Contains("not configured", telegram.LastSkipReason, StringComparison.OrdinalIgnoreCase);
    }
}