namespace AlgoTrader.Application.Abstractions;

public sealed record FubonSdkLoginOutcome(bool Linked, bool Success, string? Message, IReadOnlyList<FubonTradingAccount> Accounts);

/// <summary>Login surface for the Fubon Neo C# SDK. Implementations stay in Infrastructure/FubonNeo.</summary>
public interface IFubonSdkClient
{
    bool IsLinked { get; }

    string? LinkDetail { get; }

    FubonSdkLoginOutcome Login(FubonLoginCredentials credentials);

    void Logout();
}