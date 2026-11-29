using AlgoTrader.Application.Abstractions;
using AlgoTrader.Domain.Trading;

namespace AlgoTrader.Infrastructure.Execution;

public sealed class NullBrokerPositionSource : IBrokerPositionSource
{
    public Task<Position?> TryGetPositionAsync(string symbol, CancellationToken cancellationToken = default) =>
        Task.FromResult<Position?>(null);
}