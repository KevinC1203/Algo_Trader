using System.Reflection;
using AlgoTrader.Application.Abstractions;
using Microsoft.Extensions.Options;

namespace AlgoTrader.Infrastructure.FubonNeo;

/// <summary>
/// The only place that talks to <c>FubonNeo.Sdk</c>. The package is loaded by reflection
/// so this repo still builds before Kevin adds the nupkg.
/// Password login calls <c>FubonSDK.Login</c>. API-key login calls <c>FubonSDK.ApikeyLogin</c>.
/// Production uses <c>new FubonSDK()</c>. The test environment constructor is resolved by
/// <see cref="FubonSdkActivator"/> (typically <c>FubonSDK(30, 2, testSocketUrl)</c>).
/// </summary>
public sealed class FubonSdkGateway : IFubonSdkClient
{
    public const string TestSocket = "wss://neoapitest.fbs.com.tw/TASP/XCPXWS";

    private readonly FubonNeoOptions _options;
    private readonly Type? _sdkType;
    private object? _sdk;

    public FubonSdkGateway(IOptions<FubonNeoOptions> options)
    {
        _options = options.Value;
        _sdkType = FubonSdkLoader.ResolveSdkType(_options.SdkAssemblyPath);
        LinkDetail = _sdkType is null
            ? "Fubon SDK (FubonNeo) assembly not found. Install the 2.5.0 nupkg or set FubonNeo:SdkAssemblyPath."
            : $"Fubon SDK linked: {_sdkType.Assembly.GetName().Name}.";
    }

    public FubonSdkGateway()
        : this(Options.Create(new FubonNeoOptions()))
    {
    }

    public bool IsLinked => _sdkType is not null;

    public string? LinkDetail { get; }

    public FubonSdkLoginOutcome Login(FubonLoginCredentials credentials)
    {
        if (_sdkType is null)
        {
            return new FubonSdkLoginOutcome(false, false, LinkDetail, []);
        }

        var (instance, constructError) = FubonSdkActivator.Create(_sdkType, credentials.Environment, _options);
        if (instance is null)
        {
            return new FubonSdkLoginOutcome(true, false, constructError ?? "Could not create FubonSDK instance.", []);
        }

        _sdk = instance;
        var methodName = credentials.Method == FubonLoginMethod.ApiKey ? "ApikeyLogin" : "Login";
        var secret = credentials.Method == FubonLoginMethod.ApiKey ? credentials.ApiKey : credentials.Password;
        var method = _sdkType.GetMethod(methodName, BindingFlags.Public | BindingFlags.Instance);
        if (method is null || _sdk is null)
        {
            return new FubonSdkLoginOutcome(true, false, $"Fubon SDK has no {methodName} method.", []);
        }

        try
        {
            var result = method.Invoke(_sdk, [credentials.Account, secret, credentials.CertificatePath, credentials.CertificatePassword]);
            if (result is null)
            {
                return new FubonSdkLoginOutcome(true, false, "Fubon SDK returned an empty login result.", []);
            }

            var success = ReadBool(result, "is_success", "IsSuccess");
            var message = ReadString(result, "message", "Message");
            var data = ReadObject(result, "data", "Data");
            if (success)
            {
                TryInitRealtime(_sdk);
            }

            return new FubonSdkLoginOutcome(true, success, message, ReadAccounts(data));
        }
        catch (TargetInvocationException ex) when (ex.InnerException is not null)
        {
            return new FubonSdkLoginOutcome(true, false, ex.InnerException.Message, []);
        }
        catch (Exception ex)
        {
            return new FubonSdkLoginOutcome(true, false, ex.Message, []);
        }
    }

    public void Logout()
    {
        if (_sdk is null)
        {
            return;
        }

        var method = _sdk.GetType().GetMethod("Logout", BindingFlags.Public | BindingFlags.Instance)
            ?? _sdk.GetType().GetMethod("logout", BindingFlags.Public | BindingFlags.Instance);
        method?.Invoke(_sdk, null);
        _sdk = null;
    }

    private static void TryInitRealtime(object sdk)
    {
        var method = sdk.GetType().GetMethod("InitRealtime", BindingFlags.Public | BindingFlags.Instance)
            ?? sdk.GetType().GetMethod("initRealtime", BindingFlags.Public | BindingFlags.Instance);
        method?.Invoke(sdk, null);
    }

    private static IReadOnlyList<FubonTradingAccount> ReadAccounts(object? data)
    {
        if (data is not System.Collections.IEnumerable rows)
        {
            return [];
        }

        var accounts = new List<FubonTradingAccount>();
        foreach (var row in rows)
        {
            if (row is null)
            {
                continue;
            }

            accounts.Add(new FubonTradingAccount(
                ReadString(row, "name", "Name") ?? "",
                ReadString(row, "account", "Account") ?? "",
                ReadString(row, "branch_no", "BranchNo") ?? "",
                ReadString(row, "account_type", "AccountType") ?? ""));
        }

        return accounts;
    }

    private static bool ReadBool(object target, params string[] names)
    {
        var value = ReadObject(target, names);
        return value is bool flag && flag;
    }

    private static string? ReadString(object target, params string[] names) => ReadObject(target, names)?.ToString();

    private static object? ReadObject(object target, params string[] names)
    {
        foreach (var name in names)
        {
            var property = target.GetType().GetProperty(name, BindingFlags.Public | BindingFlags.Instance | BindingFlags.IgnoreCase);
            if (property is not null)
            {
                return property.GetValue(target);
            }
        }

        return null;
    }
}