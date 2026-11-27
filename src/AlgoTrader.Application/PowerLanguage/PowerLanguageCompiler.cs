using AlgoTrader.Application.Abstractions;

namespace AlgoTrader.Application.PowerLanguage;

/// <summary>
/// Phase 0 placeholder. It records the batch plan and refuses to emit a strategy.
/// Kevin's OB, TX_SX, and TX_EKel14 studies are golden fixtures for Phase 1;
/// they are not executed here and PowerBridge is not a dependency.
/// </summary>
public sealed class PowerLanguageCompiler : IPowerLanguageCompiler
{
    public static readonly IReadOnlyList<string> Batch1 =
    [
        "bar-close calculation (IOG off)",
        "Data2..DataN",
        "custom functions",
        "arrays",
        "per-bar SetStopLoss and SetProfitTarget",
    ];

    public static readonly IReadOnlyList<string> Batch2 =
    [
        "intrabar order generation",
        "DLL calls",
    ];

    public PowerLanguageCapabilities Capabilities { get; } = new(Batch1, Batch2);

    public Task<PowerLanguageCompilation> CompileAsync(PowerLanguageSource source, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        cancellationToken.ThrowIfCancellationRequested();
        var name = string.IsNullOrWhiteSpace(source.StrategyName) ? "(unnamed)" : source.StrategyName.Trim();
        IReadOnlyList<string> diagnostics =
        [
            $"PowerLanguage strategy '{name}' was not compiled. Phase 0 has no transpiler and does not use PowerBridge.",
            "Phase 1 batch 1 will emit an IStrategy for bar-close, Data2..DataN, custom functions, arrays, and per-bar SL/TP.",
            "Phase 1 batch 2 will add IOG and DLLs. Golden checks are Kevin's OB, TX_SX, and TX_EKel14 studies plus their trade lists.",
        ];
        return Task.FromResult(new PowerLanguageCompilation(false, null, diagnostics));
    }
}
