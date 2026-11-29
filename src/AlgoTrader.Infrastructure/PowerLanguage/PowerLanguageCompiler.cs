using AlgoTrader.Application.Abstractions;
using AlgoTrader.Application.PowerLanguage;

namespace AlgoTrader.Infrastructure.PowerLanguage;

/// <summary>
/// Batch 1 PowerLanguage compiler: lexer, parser, and a bar-close evaluator that is an
/// <see cref="IStrategy"/>. Batch 2 (IOG fills and DLLs) is still refused.
/// </summary>
public sealed class PowerLanguageCompiler : IPowerLanguageCompiler
{
    private readonly ICustomFunctionRegistry _functions;

    public PowerLanguageCompiler(ICustomFunctionRegistry functions)
    {
        _functions = functions;
    }

    public PowerLanguageCapabilities Capabilities { get; } = new(
        [
            "bar-close calculation (IOG off)",
            "Data2..DataN",
            "custom functions",
            "arrays",
            "per-bar SetStopLoss and SetProfitTarget",
            "cross / crosses over / crosses below",
            "StdDev, Highest, Lowest, KeltnerChannel, HighD/LowD/CloseD",
        ],
        [
            "intrabar order generation",
            "DLL calls",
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

        try
        {
            var program = new PowerLanguageParser(PowerLanguageLexer.Tokenize(source.Code)).Parse();
            var inputs = PowerLanguageInputs.Read(program);
            Func<IStrategy> create = () => new InterpretedPowerLanguageStrategy(name, program, _functions);
            Func<IReadOnlyDictionary<string, double>, IStrategy> createWithInputs =
                values => new InterpretedPowerLanguageStrategy(name, program, _functions, values);
            IReadOnlyList<string> notes =
            [
                "Compiled to the bar-close IStrategy evaluator. PowerBridge is not used.",
                "CloseD2 is a registered custom function and currently aliases CloseD.",
                "IOG order fills and DLL calls remain Phase 1 batch 2.",
            ];
            return Task.FromResult(new PowerLanguageCompilation(true, name, notes, create, inputs, createWithInputs));
        }
        catch (PowerLanguageParseException ex)
        {
            return Task.FromResult(new PowerLanguageCompilation(false, null, [ex.Message]));
        }
    }
}
