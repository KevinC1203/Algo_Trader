using AlgoTrader.Application.Abstractions;
using AlgoTrader.Application.Execution;
using AlgoTrader.Domain.Trading;

namespace AlgoTrader.Infrastructure.Execution;

public sealed class PaperFillSimulator : IPaperFillSimulator
{
    private readonly InMemoryOrderExecutionService _broker;

    public PaperFillSimulator(InMemoryOrderExecutionService broker)
    {
        _broker = broker;
    }

    public IReadOnlyList<BrokerExecutionEvent> OnTradePrint(double price, DateTimeOffset time)
    {
        var events = new List<BrokerExecutionEvent>();
        foreach (var ticket in _broker.OpenOrders)
        {
            var spec = new DesiredOrder(
                ticket.Order.SignalName,
                ticket.Order.Action,
                ticket.Order.Type,
                ticket.Order.Timing,
                ticket.Order.Quantity,
                ticket.Order.TriggerPrice);
            var touch = FillSimulator.OnStep(spec, price, price);
            if (!touch.Filled || !_broker.TryFill(ticket.OrderId, touch.Price, time, out var fill))
            {
                continue;
            }

            events.Add(new BrokerExecutionEvent(
                BrokerEventKind.Filled,
                ticket.OrderId,
                ticket.OrderId,
                time,
                fill.Price,
                fill.Quantity,
                "Paper fill"));
        }

        return events;
    }
}