using AlgoTrader.Domain.Market;
using AlgoTrader.Domain.Sessions;

namespace AlgoTrader.Application.Abstractions;

/// <summary>
/// Login port for Fubon Neo. Password login maps to FubonSDK.Login.
/// API-key login maps to FubonSDK.ApikeyLogin (SDK 2.2.7+).
/// Only the Fubon adapter project may reference the SDK assembly.
/// </summary>
public interface IFubonSession
{
    FubonSessionStatus Status { get; }

    Task<FubonSessionStatus> LoginAsync(FubonLoginCredentials credentials, bool remember, bool useRememberedSecrets, CancellationToken cancellationToken = default);

    Task<FubonSessionStatus> LogoutAsync(bool forgetSecrets, CancellationToken cancellationToken = default);

    Task<FubonSessionStatus> ReconnectAsync(CancellationToken cancellationToken = default);

    Task<FubonSessionStatus> SelectAccountAsync(string account, CancellationToken cancellationToken = default);
}

public enum FubonLoginMethod
{
    Password,
    ApiKey,
}

public enum FubonEnvironment
{
    Test,
    Production,
}

public enum FubonLinkState
{
    LoggedOut,
    LoggingIn,
    Connected,
    Error,
}

public sealed record FubonLoginCredentials(
    FubonLoginMethod Method,
    FubonEnvironment Environment,
    string Account,
    string CertificatePath,
    string? CertificatePassword,
    string? Password,
    string? ApiKey);

public sealed record FubonTradingAccount(string Name, string Account, string BranchNo, string AccountType);

public sealed record FubonSessionStatus(
    FubonLinkState State,
    string? Message,
    FubonEnvironment? Environment,
    FubonLoginMethod? Method,
    string? AccountMasked,
    string? ActiveAccount,
    IReadOnlyList<FubonTradingAccount> Accounts,
    bool Remembered)
{
    public static FubonSessionStatus LoggedOut { get; } = new(
        FubonLinkState.LoggedOut,
        null,
        null,
        null,
        null,
        null,
        [],
        false);
}

public static class FubonLoginValidator
{
    public static void Validate(FubonLoginCredentials credentials, bool useRememberedSecrets)
    {
        ArgumentNullException.ThrowIfNull(credentials);
        if (string.IsNullOrWhiteSpace(credentials.Account))
        {
            throw new ArgumentException("Account is required.");
        }

        if (string.IsNullOrWhiteSpace(credentials.CertificatePath))
        {
            throw new ArgumentException("Certificate path is required.");
        }

        if (!useRememberedSecrets && string.IsNullOrWhiteSpace(credentials.CertificatePassword))
        {
            throw new ArgumentException("Certificate password is required.");
        }

        if (credentials.Method == FubonLoginMethod.Password && !useRememberedSecrets && string.IsNullOrWhiteSpace(credentials.Password))
        {
            throw new ArgumentException("Password is required for password login.");
        }

        if (credentials.Method == FubonLoginMethod.ApiKey && !useRememberedSecrets && string.IsNullOrWhiteSpace(credentials.ApiKey))
        {
            throw new ArgumentException("API key is required for API key login.");
        }
    }
}

/// <summary>
/// Remembers login secrets. Windows uses Credential Manager with a DPAPI fallback.
/// Other hosts keep secrets in process memory only.
/// </summary>
public interface ISecretStore
{
    bool IsPersistent { get; }

    void Save(string key, string secret);

    string? TryRead(string key);

    void Delete(string key);
}

/// <summary>
/// One historical candle request. The downloader splits ranges so each call is under one year
/// and names the day or night session. Implementations speak domain bars, never SDK types.
/// </summary>
public interface IFubonHistoricalCandles
{
    Task<IReadOnlyList<Bar>> GetHistoricalCandlesAsync(
        string symbol,
        DateTimeOffset from,
        DateTimeOffset to,
        SessionPhase phase,
        CancellationToken cancellationToken = default);
}

public sealed record IntradayTrade(long Serial, DateTimeOffset Timestamp, double Price, double Size);

public sealed record IntradayTradePage(IReadOnlyList<IntradayTrade> Trades, string? NextCursor);

/// <summary>
/// Intraday recovery surface: today's 1-minute candles, paged trades, and the post-17:30 historical check.
/// </summary>
public interface IFubonIntradaySource
{
    Task<IReadOnlyList<Bar>> GetIntradayCandlesAsync(string symbol, DateOnly tradingDate, CancellationToken cancellationToken = default);

    Task<IntradayTradePage> GetIntradayTradesAsync(
        string symbol,
        DateOnly tradingDate,
        string? cursor,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<Bar>> GetHistoricalCandlesAsync(string symbol, DateOnly tradingDate, CancellationToken cancellationToken = default);
}

/// <summary>Raised by the adapter when a live Fubon call cannot be made.</summary>
public sealed class FubonAdapterUnavailableException : InvalidOperationException
{
    public FubonAdapterUnavailableException()
        : base("Fubon SDK is not linked. This call stays inside the adapter until Kevin verifies the live session.")
    {
    }
}
