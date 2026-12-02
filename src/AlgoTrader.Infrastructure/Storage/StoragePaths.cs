using System.Reflection;
using Microsoft.Extensions.Configuration;

namespace AlgoTrader.Infrastructure.Storage;

/// <summary>
/// Resolves SQLite and DuckDB locations. Test hosts get a fresh directory per call so
/// parallel <c>WebApplicationFactory</c> instances do not open one DuckDB file together.
/// DuckDB rejects overlapping catalog writes ("write-write conflict") on a shared file.
/// </summary>
internal static class StoragePaths
{
    public static string SqliteDatabase(IConfiguration configuration) =>
        ResolveFile(configuration["Storage:SqlitePath"], "algotrader.db");

    public static string ResearchRoot(IConfiguration configuration) =>
        ResolveDirectory(configuration["Storage:ResearchPath"], "research");

    public static string ParquetRoot(IConfiguration configuration) =>
        ResolveDirectory(configuration["Storage:ParquetRoot"], "parquet");

    public static bool IsAutomatedTestHost()
    {
        var entry = Assembly.GetEntryAssembly()?.GetName().Name;
        if (entry is not null && entry.Contains("testhost", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
        {
            var name = assembly.GetName().Name;
            if (name is "xunit.core" or "xunit.execution.dotnet" or "nunit.framework")
            {
                return true;
            }
        }

        return false;
    }

    private static string ResolveFile(string? configured, string leaf)
    {
        if (!string.IsNullOrWhiteSpace(configured))
        {
            return configured;
        }

        return Path.Combine(Root(), leaf);
    }

    private static string ResolveDirectory(string? configured, string leaf)
    {
        if (!string.IsNullOrWhiteSpace(configured))
        {
            return configured;
        }

        return Path.Combine(Root(), leaf);
    }

    private static string Root()
    {
        if (IsAutomatedTestHost())
        {
            return Path.Combine(Path.GetTempPath(), "algotrader-tests", Guid.NewGuid().ToString("N"));
        }

        return Path.Combine(AppContext.BaseDirectory, "data");
    }
}
