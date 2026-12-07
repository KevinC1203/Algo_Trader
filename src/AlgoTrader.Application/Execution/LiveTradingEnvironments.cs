using AlgoTrader.Application.Abstractions;

namespace AlgoTrader.Application.Execution;

/// <summary>Normalized <c>LiveTrading:Environment</c> values. Only Test and Production are valid.</summary>
public static class LiveTradingEnvironments
{
    public const string Test = "Test";

    public const string Production = "Production";

    public static bool TryParse(string? value, out string normalized)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            normalized = "";
            return false;
        }

        if (string.Equals(value, Test, StringComparison.OrdinalIgnoreCase))
        {
            normalized = Test;
            return true;
        }

        if (string.Equals(value, Production, StringComparison.OrdinalIgnoreCase))
        {
            normalized = Production;
            return true;
        }

        normalized = value.Trim();
        return false;
    }

    public static FubonEnvironment ToFubonEnvironment(string normalized) =>
        string.Equals(normalized, Production, StringComparison.OrdinalIgnoreCase)
            ? FubonEnvironment.Production
            : FubonEnvironment.Test;

    public static bool IsProduction(string normalized) =>
        string.Equals(normalized, Production, StringComparison.OrdinalIgnoreCase);
}