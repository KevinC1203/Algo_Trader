using AlgoTrader.Application.Abstractions;
using AlgoTrader.Domain.Trading;

namespace AlgoTrader.Application.Execution;

public sealed class PositionSynchronizer : IPositionSynchronizer
{
    public PositionReconciliation Reconcile(Position theoretical, Position broker)
    {
        ArgumentNullException.ThrowIfNull(theoretical);
        ArgumentNullException.ThrowIfNull(broker);
        var delta = broker.SignedQuantity - theoretical.SignedQuantity;
        var inSync = delta == 0;
        var detail = inSync
            ? "Theoretical and broker positions match."
            : $"Broker is {delta:+0;-0;0} contracts versus theoretical {Describe(theoretical)}.";
        return new PositionReconciliation(theoretical, broker, delta, inSync, detail);
    }

    private static string Describe(Position position) =>
        position.IsFlat ? "flat" : $"{position.Side} {position.Quantity}";
}
