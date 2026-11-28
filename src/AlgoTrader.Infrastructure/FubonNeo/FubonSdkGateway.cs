using System.Reflection;
using AlgoTrader.Application.Abstractions;

namespace AlgoTrader.Infrastructure.FubonNeo;

public sealed record FubonSdkLoginOutcome(bool Linked, bool Success, string? Message, IReadOnlyList<FubonTradingAccount> Accounts);

/// <summary>
/// The only place that talks to <c>FubonNeo.Sdk</c>. The package is loaded by reflection
/// so this repo still builds before Kevin adds the nupkg.
/// Password login calls <c>FubonSDK.Login</c>. API-key login calls <c>FubonSDK.ApikeyLogin</c>.
/// Production uses <c>new FubonSDK()</c>. The test environment uses
/// <c>new FubonSDK(30, 3, "wss://neoapitest.fbs.com.tw/TASP/XCPXWS")</c>.
/// </summary>
public interface IFubonSdkClient
{
    bool IsLinked { get; }

    FubonSdkLoginOutcome Login(FubonLoginCredentials credentials);

    void Logout();
}

public sealed class FubonSdkGateway : IFubonSdkClient
{
    public const string TestSocket = "wss://neoapitest.fbs.com.tw/TASP/XCPXWS";

    private object? _sdk;

    public bool IsLinked => SdkType() is not null;

    public FubonSdkLoginOutcome Login(FubonLoginCredentials credentials)
    {
        var type = SdkType();
        if (type is null)
        {
            return new FubonSdkLoginOutcome(false, false, "Fubon SDK is not linked. Login was not sent.", []);
        }

        _sdk = credentials.Environment == FubonEnvironment.Test
            ? Activator.CreateInstance(type, 30, 3, TestSocket)
            : Activator.CreateInstance(type);
        var methodName = credentials.Method == FubonLoginMethod.ApiKey ? "ApikeyLogin" : "Login";
        var secret = credentials.Method == FubonLoginMethod.ApiKey ? credentials.ApiKey : credentials.Password;
        var method = type.GetMethod(methodName, BindingFlags.Public | BindingFlags.Instance);
        if (method is null || _sdk is null)
        {
            return new FubonSdkLoginOutcome(true, false, $"Fubon SDK has no {methodName} method.", []);
        }

        var result = method.Invoke(_sdk, [credentials.Account, secret, credentials.CertificatePath, credentials.CertificatePassword]);
        if (result is null)
        {
            return new FubonSdkLoginOutcome(true, false, "Fubon SDK returned an empty login result.", []);
        }

        var success = ReadBool(result, "is_success", "IsSuccess");
        var message = ReadString(result, "message", "Message");
        var data = ReadObject(result, "data", "Data");
        return new FubonSdkLoginOutcome(true, success, message, ReadAccounts(data));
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

    private static Type? SdkType() => Type.GetType("FubonNeo.Sdk.FubonSDK, FubonNeo");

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
