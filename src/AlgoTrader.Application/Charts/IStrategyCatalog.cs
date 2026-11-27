using AlgoTrader.Domain.Backtest;

namespace AlgoTrader.Application.Charts;

public interface IStrategyCatalog
{
    IReadOnlyList<StrategyChart> List();

    StrategyChart Get(string id);

    /// <summary>Re-runs a native strategy. PowerLanguage profiles throw until Phase 1.</summary>
    BacktestReport RerunNative(string id);
}
