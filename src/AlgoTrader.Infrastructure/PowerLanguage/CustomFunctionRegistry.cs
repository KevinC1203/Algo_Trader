using AlgoTrader.Application.PowerLanguage;

namespace AlgoTrader.Infrastructure.PowerLanguage;

public sealed class CustomFunctionRegistry : ICustomFunctionRegistry
{
    private readonly Dictionary<string, ElFunction> _functions = new(StringComparer.OrdinalIgnoreCase);

    public CustomFunctionRegistry()
    {
        // Legacy samples called CloseD2(1). The real function is not in public exports.
        // Until it is supplied, CloseD2 reads the same calendar-day close as CloseD.
        Register("CloseD2", (context, args) => context.CloseD(args.Count == 0 ? 0 : (int)args[0]));
    }

    public void Register(string name, ElFunction function)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        _functions[name.Trim()] = function;
    }

    public bool TryGet(string name, out ElFunction function) => _functions.TryGetValue(name, out function!);
}
