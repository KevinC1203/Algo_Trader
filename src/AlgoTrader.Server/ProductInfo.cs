using System.Reflection;

namespace AlgoTrader.Server;

/// <summary>
/// Phase and version published by <c>/api/health</c>. The phase is the major
/// component of the assembly version set in <c>Directory.Build.props</c>.
/// </summary>
public static class ProductInfo
{
    static ProductInfo()
    {
        var assembly = typeof(ProductInfo).Assembly;
        var version = assembly.GetName().Version;
        Phase = version?.Major ?? 0;
        var informational = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        Version = Normalize(informational) ?? version?.ToString(3) ?? "0.0.0";
    }

    public static int Phase { get; }

    public static string Version { get; }

    private static string? Normalize(string? informational)
    {
        if (string.IsNullOrWhiteSpace(informational))
        {
            return null;
        }

        var plus = informational.IndexOf('+', StringComparison.Ordinal);
        var text = (plus >= 0 ? informational[..plus] : informational).Trim();
        return text.Length == 0 ? null : text;
    }
}
