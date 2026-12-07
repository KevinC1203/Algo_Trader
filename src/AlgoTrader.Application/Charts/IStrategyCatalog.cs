using AlgoTrader.Application.Abstractions;
using AlgoTrader.Application.PowerLanguage;
using AlgoTrader.Domain.Backtest;
using AlgoTrader.Domain.Market;

namespace AlgoTrader.Application.Charts;

public interface IStrategyCatalog
{
    IReadOnlyList<StrategyChart> List();

    StrategyChart Get(string id);

    bool CanRun(string id);

    IReadOnlyList<StrategyParameter> Inputs(string id);

    /// <summary>Re-runs a native or imported strategy. A default config keeps commission and tax at zero.</summary>
    BacktestReport Run(string id, BacktestConfig config, IReadOnlyDictionary<string, double>? inputs = null);

    Func<IReadOnlyDictionary<string, double>, IStrategy> CreateFactory(string id);

    MultiDataSeries LoadSeries(string id);

    /// <summary>Re-runs a native or imported strategy with zero costs.</summary>
    BacktestReport RerunNative(string id);

    Task<StrategyImportResult> ImportAsync(StrategyImportRequest request, CancellationToken cancellationToken = default);

    /// <summary>Original Pine text saved at import. Empty when the id is not a Pine study.</summary>
    bool TryGetPineSource(string strategyId, out string source);

    /// <summary>Removes an imported study. Built-in catalog entries stay.</summary>
    bool TryDeleteImported(string strategyId);
}
