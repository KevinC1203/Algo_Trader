using AlgoTrader.Domain.Backtest;
using AlgoTrader.Domain.Sessions;

namespace AlgoTrader.Application.Research;

public sealed record InputSpec(string Name, string Mode, double? Value, double? Start, double? End, double? Step);

public sealed record StudySettings(
    double CommissionPerSide,
    double TransactionTaxRate,
    double SlippagePoints,
    double InitialCapital,
    bool IntrabarOrderGeneration,
    int MaxEntriesPerDirection,
    string Session)
{
    public static StudySettings Zero { get; } = new(0, 0, 0, 100_000, false, 1, "taiwan-index");

    public BacktestConfig ToBacktestConfig()
    {
        return new BacktestConfig
        {
            InitialCapital = InitialCapital,
            CommissionPerContractPerSide = CommissionPerSide,
            TransactionTaxRate = TransactionTaxRate,
            SlippagePoints = SlippagePoints,
            IntrabarOrderGeneration = IntrabarOrderGeneration,
            MaxEntriesPerDirection = MaxEntriesPerDirection,
            Session = ResolveSession(Session),
        };
    }

    public void Validate()
    {
        ToBacktestConfig().EnsureValid();
        _ = ResolveSession(Session);
    }

    public static TradingSession ResolveSession(string session)
    {
        if (string.Equals(session, "taiwan-index", StringComparison.OrdinalIgnoreCase))
        {
            return TradingSession.TaiwanIndexFutures;
        }

        throw new ArgumentException($"Unknown session '{session}'.");
    }
}

public static class InputGrid
{
    public const int MaxCombinations = 20_000;

    public static int Count(IReadOnlyList<InputSpec> inputs)
    {
        var grid = ToGrid(inputs);
        var count = 1;
        foreach (var values in grid.Values)
        {
            checked
            {
                count *= values.Count;
            }
        }

        if (count > MaxCombinations)
        {
            throw new ArgumentException($"Combination count {count} exceeds {MaxCombinations}.");
        }

        return count;
    }

    public static IReadOnlyDictionary<string, IReadOnlyList<double>> ToGrid(IReadOnlyList<InputSpec> inputs)
    {
        ArgumentNullException.ThrowIfNull(inputs);
        if (inputs.Count == 0)
        {
            throw new ArgumentException("At least one input is required.");
        }

        var grid = new Dictionary<string, IReadOnlyList<double>>(StringComparer.OrdinalIgnoreCase);
        foreach (var input in inputs)
        {
            if (string.IsNullOrWhiteSpace(input.Name))
            {
                throw new ArgumentException("Input name is required.");
            }

            if (grid.ContainsKey(input.Name))
            {
                throw new ArgumentException($"Input '{input.Name}' is listed twice.");
            }

            grid[input.Name] = Values(input);
        }

        return grid;
    }

    private static IReadOnlyList<double> Values(InputSpec input)
    {
        if (string.Equals(input.Mode, "fixed", StringComparison.OrdinalIgnoreCase))
        {
            if (input.Value is not double value || !double.IsFinite(value))
            {
                throw new ArgumentException($"Input '{input.Name}' needs a fixed value.");
            }

            return [value];
        }

        if (!string.Equals(input.Mode, "range", StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException($"Input '{input.Name}' mode must be fixed or range.");
        }

        if (input.Start is not double start || input.End is not double end || input.Step is not double step)
        {
            throw new ArgumentException($"Input '{input.Name}' needs start, end, and step.");
        }

        if (!double.IsFinite(start) || !double.IsFinite(end) || !double.IsFinite(step) || step <= 0 || end < start)
        {
            throw new ArgumentException($"Input '{input.Name}' range is invalid.");
        }

        var values = new List<double>();
        for (var value = start; value <= end + (step * 1e-9); value += step)
        {
            values.Add(value);
            if (values.Count > InputGrid.MaxCombinations)
            {
                throw new ArgumentException($"Input '{input.Name}' has too many steps.");
            }
        }

        if (values.Count == 0)
        {
            throw new ArgumentException($"Input '{input.Name}' produced no values.");
        }

        return values;
    }
}
