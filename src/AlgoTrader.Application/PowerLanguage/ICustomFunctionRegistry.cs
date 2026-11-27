using AlgoTrader.Application.Abstractions;

namespace AlgoTrader.Application.PowerLanguage;

/// <summary>
/// User and house functions called from PowerLanguage (`CloseD2`, studies, and later DLLs).
/// Built-ins such as <c>Average</c> and <c>KeltnerChannel</c> stay inside the compiler.
/// </summary>
public interface ICustomFunctionRegistry
{
    void Register(string name, ElFunction function);

    bool TryGet(string name, out ElFunction function);
}

public delegate double ElFunction(IStrategyContext context, IReadOnlyList<double> arguments);
