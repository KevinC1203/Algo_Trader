using System.Reflection;
using System.Text;
using AlgoTrader.Application.Abstractions;

namespace AlgoTrader.Infrastructure.FubonNeo;

/// <summary>Creates <c>FubonSDK</c> instances without a compile-time reference (constructor shapes differ by SDK build).</summary>
internal static class FubonSdkActivator
{
    public static (object? Instance, string? Error) Create(Type sdkType, FubonEnvironment environment, FubonNeoOptions options)
    {
        if (environment == FubonEnvironment.Test)
        {
            var url = string.IsNullOrWhiteSpace(options.TestWebSocketUrl)
                ? FubonSdkGateway.TestSocket
                : options.TestWebSocketUrl!;
            var attempted = new List<string>();
            foreach (var (first, second) in TestArgumentPairs(options))
            {
                if (TryInvokeIntIntString(sdkType, first, second, url, out var instance))
                {
                    return (instance, null);
                }

                attempted.Add($"({first}, {second}, \"{url}\")");
            }

            var available = DescribeConstructors(sdkType);
            return (null,
                "Could not construct FubonSDK for the test environment. "
                + $"Tried: {string.Join(", ", attempted)}. "
                + available
                + " Set FubonNeo:TestConstructorArg1 and TestConstructorArg2 in appsettings (official samples often use 30 and 2).");
        }

        return CreateParameterless(sdkType);
    }

    private static IEnumerable<(int First, int Second)> TestArgumentPairs(FubonNeoOptions options)
    {
        var seen = new HashSet<(int, int)>();
        foreach (var pair in new[]
                 {
                     (options.TestConstructorArg1, options.TestConstructorArg2),
                     (30, 2),
                     (30, 3),
                 })
        {
            if (seen.Add(pair))
            {
                yield return pair;
            }
        }
    }

    private static (object? Instance, string? Error) CreateParameterless(Type sdkType)
    {
        var ctor = sdkType.GetConstructor(Type.EmptyTypes);
        if (ctor is null)
        {
            return (null, "FubonSDK has no parameterless constructor. " + DescribeConstructors(sdkType));
        }

        try
        {
            return (ctor.Invoke(null), null);
        }
        catch (Exception ex)
        {
            return (null, Unwrap(ex).Message);
        }
    }

    private static bool TryInvokeIntIntString(Type sdkType, int first, int second, string url, out object? instance)
    {
        instance = null;
        foreach (var ctor in sdkType.GetConstructors(BindingFlags.Public | BindingFlags.Instance))
        {
            var parameters = ctor.GetParameters();
            if (parameters.Length != 3
                || parameters[0].ParameterType != typeof(int)
                || parameters[1].ParameterType != typeof(int)
                || parameters[2].ParameterType != typeof(string))
            {
                continue;
            }

            try
            {
                instance = ctor.Invoke([first, second, url]);
                return true;
            }
            catch (TargetInvocationException)
            {
            }
            catch (MissingMethodException)
            {
            }
        }

        return false;
    }

    private static string DescribeConstructors(Type sdkType)
    {
        var ctors = sdkType.GetConstructors(BindingFlags.Public | BindingFlags.Instance);
        if (ctors.Length == 0)
        {
            return "No public constructors were found on FubonSDK.";
        }

        var builder = new StringBuilder("Available public constructors: ");
        for (var i = 0; i < ctors.Length; i++)
        {
            if (i > 0)
            {
                builder.Append("; ");
            }

            var signature = string.Join(", ", Array.ConvertAll(ctors[i].GetParameters(), p => p.ParameterType.Name + " " + p.Name));
            builder.Append('(').Append(signature).Append(')');
        }

        builder.Append('.');
        return builder.ToString();
    }

    private static Exception Unwrap(Exception ex) =>
        ex is TargetInvocationException tie && tie.InnerException is not null ? tie.InnerException : ex;
}