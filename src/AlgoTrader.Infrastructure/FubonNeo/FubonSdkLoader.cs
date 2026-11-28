using System.Reflection;
using System.Runtime.Loader;

namespace AlgoTrader.Infrastructure.FubonNeo;

/// <summary>
/// Locates the Fubon Neo C# assembly without hard-referencing it (CI builds without the nupkg).
/// Kevin can link via NuGet PackageReference (assembly name FubonNeo), a DLL path in config,
/// or environment variable ALGOTRADER_FUBON_SDK_DLL.
/// </summary>
public static class FubonSdkLoader
{
    public const string SdkTypeName = "FubonNeo.Sdk.FubonSDK";

    public static Assembly? LoadAssembly(string? configuredPath)
    {
        foreach (var candidate in CandidatePaths(configuredPath))
        {
            try
            {
                if (!File.Exists(candidate))
                {
                    continue;
                }

                return AssemblyLoadContext.Default.LoadFromAssemblyPath(Path.GetFullPath(candidate));
            }
            catch
            {
                // try next candidate
            }
        }

        foreach (var name in new[] { "FubonNeo", "FubonNeo.Sdk" })
        {
            try
            {
                return Assembly.Load(name);
            }
            catch (FileNotFoundException)
            {
            }
            catch (FileLoadException)
            {
            }
        }

        return null;
    }

    public static Type? ResolveSdkType(string? configuredPath)
    {
        var assembly = LoadAssembly(configuredPath);
        return assembly?.GetType(SdkTypeName, throwOnError: false, ignoreCase: true)
            ?? assembly?.GetType("FubonNeo.Sdk.FubonSDK", throwOnError: false);
    }

    private static IEnumerable<string> CandidatePaths(string? configuredPath)
    {
        if (!string.IsNullOrWhiteSpace(configuredPath))
        {
            yield return configuredPath;
        }

        var env = Environment.GetEnvironmentVariable("ALGOTRADER_FUBON_SDK_DLL");
        if (!string.IsNullOrWhiteSpace(env))
        {
            yield return env;
        }

        var baseDir = AppContext.BaseDirectory;
        yield return Path.Combine(baseDir, "FubonNeo.dll");
        yield return Path.Combine(baseDir, "lib", "FubonNeo.dll");
    }
}