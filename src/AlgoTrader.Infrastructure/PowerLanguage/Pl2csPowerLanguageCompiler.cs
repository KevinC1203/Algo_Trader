using AlgoTrader.Application.Abstractions;
using PlHost = PL2CS.Runtime;

namespace AlgoTrader.Infrastructure.PowerLanguage;

/// <summary>
/// Compiles PowerLanguage with PL2CS's Roslyn host. The returned strategy is a
/// <see cref="Pl2csHostedStrategy"/>: <see cref="IBacktestEngine"/> runs PL2CS's engine
/// instead of the bar-close interpreter.
/// </summary>
public sealed class Pl2csPowerLanguageCompiler : IPowerLanguageCompiler
{
    private readonly PlHost.RoslynPowerLanguageCompiler _compiler = new();

    public PowerLanguageCapabilities Capabilities { get; } = new(
        [
            "Roslyn compile to PL2CS.Runtime.IStrategy",
            "PL2CS backtest engine and MultiCharts fill rules",
            "522-function MultiCharts library",
            "Data1 and Data2",
            "strategy input overrides",
        ],
        [
            "AlgoTrader bar-close fills (backtests go through IBacktestEngine)",
            "Data3 and later",
        ]);

    public Task<PowerLanguageCompilation> CompileAsync(PowerLanguageSource source, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        cancellationToken.ThrowIfCancellationRequested();
        var name = string.IsNullOrWhiteSpace(source.StrategyName) ? "PowerLanguage" : source.StrategyName.Trim();
        if (string.IsNullOrWhiteSpace(source.Code))
        {
            return Task.FromResult(new PowerLanguageCompilation(false, null, ["PowerLanguage source is empty."]));
        }

        PlHost.CompiledStrategy compiled;
        try
        {
            compiled = _compiler.Compile(source.Code, new PlHost.CompileRequest { ClassName = name });
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return Task.FromResult(new PowerLanguageCompilation(false, null, [ex.Message]));
        }

        var diagnostics = compiled.Diagnostics.Select(diagnostic => diagnostic.ToString()).ToList();
        if (!compiled.Success)
        {
            return Task.FromResult(new PowerLanguageCompilation(false, null, diagnostics));
        }

        var inputs = Pl2csInputReader.Read(source.Code);
        diagnostics.Insert(0, "Compiled with PL2CS. Backtests run on the PL2CS engine.");
        Func<IReadOnlyDictionary<string, double>, IStrategy> createWithInputs =
            values => new Pl2csHostedStrategy(name, compiled.Factory, inputs, values);
        Func<IStrategy> create = () => createWithInputs(new Dictionary<string, double>());
        return Task.FromResult(new PowerLanguageCompilation(true, name, diagnostics, create, inputs, createWithInputs));
    }
}
