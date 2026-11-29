using AlgoTrader.Domain.Trading;

namespace AlgoTrader.Application.Abstractions;

/// <summary>Paper venue: touches open broker tickets against a trade print.</summary>
public interface IPaperFillSimulator
{
    IReadOnlyList<BrokerExecutionEvent> OnTradePrint(double price, DateTimeOffset time);
}