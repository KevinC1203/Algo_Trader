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
}
