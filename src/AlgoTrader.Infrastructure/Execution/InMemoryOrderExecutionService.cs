using AlgoTrader.Application.Abstractions;
using AlgoTrader.Domain.Trading;

namespace AlgoTrader.Infrastructure.Execution;

/// <summary>Paper order book used until the Fubon Neo trading endpoints are attached.</summary>
public sealed class InMemoryOrderExecutionService : IOrderExecutionService
{
    private readonly Lock _gate = new();
    private readonly Dictionary<string, OrderTicket> _open = [];
    private readonly List<Fill> _fills = [];

    public Task<OrderTicket> SubmitAsync(Order order, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(order);
        var ticket = new OrderTicket(order.Id, order, DateTimeOffset.UtcNow);
        lock (_gate)
        {
            _open[order.Id] = ticket;
        }

        return Task.FromResult(ticket);
    }

    public Task CancelAsync(string orderId, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_gate)
        {
            if (!_open.Remove(orderId))
            {
                throw new KeyNotFoundException($"Order '{orderId}' is not open.");
            }
        }

        return Task.CompletedTask;
    }

    public Task<OrderTicket> AmendAsync(string orderId, Order order, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(order);
        lock (_gate)
        {
            if (!_open.ContainsKey(orderId))
            {
                throw new KeyNotFoundException($"Order '{orderId}' is not open.");
            }

            var ticket = new OrderTicket(orderId, order, DateTimeOffset.UtcNow);
            _open[orderId] = ticket;
            return Task.FromResult(ticket);
        }
    }

    public IReadOnlyList<OrderTicket> OpenOrders
    {
        get
        {
            lock (_gate)
            {
                return _open.Values.ToArray();
            }
        }
    }

    public IReadOnlyList<Fill> RecentFills
    {
        get
        {
            lock (_gate)
            {
                return _fills.ToArray();
            }
        }
    }

    public bool TryFill(string orderId, double price, DateTimeOffset time, out Fill fill)
    {
        fill = null!;
        lock (_gate)
        {
            if (!_open.TryGetValue(orderId, out var ticket))
            {
                return false;
            }

            _open.Remove(orderId);
            fill = new Fill(
                orderId,
                ticket.Order.SignalName,
                ticket.Order.Action,
                time,
                price,
                ticket.Order.Quantity,
                0,
                0);
            _fills.Add(fill);
            return true;
        }
    }
}
