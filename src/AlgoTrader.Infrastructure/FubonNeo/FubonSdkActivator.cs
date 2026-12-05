using System.Reflection;
using System.Text;
using AlgoTrader.Application.Abstractions;

namespace AlgoTrader.Infrastructure.FubonNeo;

/// <summary>
/// Creates <c>FubonSDK</c> instances without a compile-time reference.
/// FubonNeo 2.5.0 test ctors: <c>FubonSDK(string url)</c> or <c>FubonSDK(ulong pongInterval, long missedCount, string url)</c>.
/// </summary>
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

            if (TryActivate(sdkType, [url], out var urlOnly))
            {
                return (urlOnly, null);
            }

            attempted.Add($"(\"{url}\")");

            foreach (var (first, second) in TestArgumentPairs(options))
            {
                if (TryActivate(sdkType, [first, second, url], out var triple))
                {
                    return (triple, null);
                }

                attempted.Add($"({first}, {second}, \"{url}\")");
            }

            var available = DescribeConstructors(sdkType);
            return (null,
                "Could not construct FubonSDK for the test environment. "
                + $"Tried: {string.Join(", ", attempted)}. "
                + available
                + " Configure FubonNeo:TestWebSocketUrl or TestConstructorArg1/2 (ping interval and missed pong count; see ping/pong guide).");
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

    private static bool TryActivate(Type sdkType, IReadOnlyList<object?> templateArgs, out object? instance)
    {
        instance = null;
        foreach (var ctor in sdkType.GetConstructors(BindingFlags.Public | BindingFlags.Instance))
        {
            var parameters = ctor.GetParameters();
            if (parameters.Length != templateArgs.Count)
            {
                continue;
            }

            var invokeArgs = new object?[parameters.Length];
            if (!TryBindArguments(templateArgs, parameters, invokeArgs))
            {
                continue;
            }

            try
            {
                instance = ctor.Invoke(invokeArgs);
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

    private static bool TryBindArguments(
        IReadOnlyList<object?> templateArgs,
        ParameterInfo[] parameters,
        object?[] invokeArgs)
    {
        for (var i = 0; i < parameters.Length; i++)
        {
            var value = templateArgs[i];
            var parameterType = parameters[i].ParameterType;
            if (parameterType == typeof(string))
            {
                if (value is not string text)
                {
                    return false;
                }

                invokeArgs[i] = text;
                continue;
            }

            if (!IsNumeric(parameterType))
            {
                return false;
            }

            if (value is null)
            {
                return false;
            }

            try
            {
                invokeArgs[i] = Convert.ChangeType(value, parameterType);
            }
            catch
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsNumeric(Type type) =>
        type == typeof(int)
        || type == typeof(long)
        || type == typeof(ulong)
        || type == typeof(uint)
        || type == typeof(short)
        || type == typeof(ushort)
        || type == typeof(byte)
        || type == typeof(sbyte);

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