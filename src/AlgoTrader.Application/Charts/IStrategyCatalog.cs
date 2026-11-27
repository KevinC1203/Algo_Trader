using AlgoTrader.Application.PowerLanguage;
using AlgoTrader.Domain.Backtest;

namespace AlgoTrader.Application.Charts;

public interface IStrategyCatalog
{
    IReadOnlyList<StrategyChart> List();

    StrategyChart Get(string id);

    /// <summary>Re-runs a native or imported strategy.</summary>
    BacktestReport RerunNative(string id);

    Task<StrategyImportResult> ImportAsync(StrategyImportRequest request, CancellationToken cancellationToken = default);
}
