using AlgoTrader.Domain.Backtest;
using AlgoTrader.Domain.Market;

namespace AlgoTrader.Application.Abstractions;

public interface IBacktestEngine
{
    BacktestReport Run(IStrategy strategy, MultiDataSeries data, BacktestConfig config);
}

public sealed record OptimizationRequest(
    Func<IReadOnlyDictionary<string, double>, IStrategy> StrategyFactory,
    MultiDataSeries Data,
    BacktestConfig Config,
    IReadOnlyDictionary<string, IReadOnlyList<double>> Grid);

public sealed record OptimizationTrial(
    IReadOnlyDictionary<string, double> Parameters,
    double NetProfit,
    int TradeCount);

public sealed record OptimizationResult(
    IReadOnlyList<OptimizationTrial> Trials,
    OptimizationTrial? Best);

/// <summary>Indexes into Data1. End indexes are exclusive.</summary>
public sealed record WalkForwardWindow(
    int InSampleStart,
    int InSampleEnd,
    int OutSampleStart,
    int OutSampleEnd);

public sealed record WalkForwardRequest(
    Func<IReadOnlyDictionary<string, double>, IStrategy> StrategyFactory,
    MultiDataSeries Data,
    BacktestConfig Config,
    IReadOnlyDictionary<string, IReadOnlyList<double>> Grid,
    IReadOnlyList<WalkForwardWindow> Windows);

public sealed record WalkForwardSliceResult(
    WalkForwardWindow Window,
    IReadOnlyDictionary<string, double> ChosenParameters,
    BacktestReport OutOfSample);

public sealed record WalkForwardResult(IReadOnlyList<WalkForwardSliceResult> Slices);

public interface IParameterOptimizer
{
    Task<OptimizationResult> OptimizeAsync(OptimizationRequest request, CancellationToken cancellationToken = default);

    Task<WalkForwardResult> WalkForwardAsync(WalkForwardRequest request, CancellationToken cancellationToken = default);
}

public interface IPortfolioReportCombiner
{
    CombinedPortfolioReport Combine(IReadOnlyList<(string Name, BacktestReport Report)> reports, double initialCapital);
}

public sealed record PowerLanguageSource(string StrategyName, string Code, string? Path = null);

public sealed record PowerLanguageCompilation(
    bool Success,
    string? GeneratedStrategyName,
    IReadOnlyList<string> Diagnostics,
    Func<IStrategy>? CreateStrategy = null,
    IReadOnlyList<StrategyParameter>? Inputs = null,
    Func<IReadOnlyDictionary<string, double>, IStrategy>? CreateWithInputs = null);

public sealed record PowerLanguageCapabilities(
    IReadOnlyList<string> Batch1,
    IReadOnlyList<string> Batch2);

/// <summary>
/// Dual-track compiler port. Phase 0 does not parse or execute PowerLanguage.
/// Phase 1 batch 1 targets bar-close, Data2..DataN, custom functions, arrays, and per-bar SL/TP.
/// Batch 2 adds IOG and DLL calls. Output will be an <see cref="IStrategy"/>, never a PowerBridge runtime.
/// </summary>
public interface IPowerLanguageCompiler
{
    PowerLanguageCapabilities Capabilities { get; }

    Task<PowerLanguageCompilation> CompileAsync(PowerLanguageSource source, CancellationToken cancellationToken = default);
}
