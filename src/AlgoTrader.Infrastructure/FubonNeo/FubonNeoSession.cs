using AlgoTrader.Application.Abstractions;

namespace AlgoTrader.Infrastructure.FubonNeo;

public sealed class FubonNeoSession : IFubonSession
{
    private const string PasswordKey = "fubon.password";
    private const string ApiKeyKey = "fubon.apiKey";
    private const string CertificatePasswordKey = "fubon.certificatePassword";

    private readonly ISecretStore _secrets;
    private readonly IFubonSdkClient _sdk;
    private readonly Lock _gate = new();
    private FubonLoginCredentials? _profile;
    private FubonSessionStatus _status = FubonSessionStatus.LoggedOut;

    public FubonNeoSession(ISecretStore secrets, IFubonSdkClient sdk)
    {
        _secrets = secrets;
        _sdk = sdk;
    }

    public FubonSessionStatus Status
    {
        get
        {
            lock (_gate)
            {
                return _status;
            }
        }
    }

    public Task<FubonSessionStatus> LoginAsync(
        FubonLoginCredentials credentials,
        bool remember,
        bool useRememberedSecrets,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var material = Materialize(credentials, useRememberedSecrets);
        FubonLoginValidator.Validate(material, useRememberedSecrets: false);
        Set(Logged(FubonLinkState.LoggingIn, "Logging in.", material, [], null, remember));
        var outcome = _sdk.Login(material);
        if (!outcome.Success)
        {
            return Task.FromResult(Set(Logged(FubonLinkState.Error, outcome.Message ?? "Login failed.", material, [], null, remember)));
        }

        if (remember)
        {
            Remember(material);
        }

        var active = PreferFutures(outcome.Accounts);
        lock (_gate)
        {
            _profile = material;
        }

        return Task.FromResult(Set(Logged(FubonLinkState.Connected, outcome.Message, material, outcome.Accounts, active, remember)));
    }

    public Task<FubonSessionStatus> LogoutAsync(bool forgetSecrets, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        _sdk.Logout();
        if (forgetSecrets)
        {
            _secrets.Delete(PasswordKey);
            _secrets.Delete(ApiKeyKey);
            _secrets.Delete(CertificatePasswordKey);
        }

        lock (_gate)
        {
            _profile = null;
        }

        return Task.FromResult(Set(FubonSessionStatus.LoggedOut with { Remembered = !forgetSecrets && HasRememberedSecret() }));
    }

    public Task<FubonSessionStatus> ReconnectAsync(CancellationToken cancellationToken = default)
    {
        FubonLoginCredentials? profile;
        lock (_gate)
        {
            profile = _profile;
        }

        if (profile is null)
        {
            return Task.FromResult(Set(FubonSessionStatus.LoggedOut with
            {
                State = FubonLinkState.Error,
                Message = "There is no previous Fubon session to reconnect.",
            }));
        }

        return LoginAsync(profile, remember: false, useRememberedSecrets: true, cancellationToken);
    }

    public Task<FubonSessionStatus> SelectAccountAsync(string account, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_gate)
        {
            var match = _status.Accounts.FirstOrDefault(item => item.Account == account && item.AccountType.Equals("futopt", StringComparison.OrdinalIgnoreCase));
            if (match is null)
            {
                throw new ArgumentException("Choose a futures account returned by the login.");
            }

            _status = _status with { ActiveAccount = match.Account };
            return Task.FromResult(_status);
        }
    }

    private FubonLoginCredentials Materialize(FubonLoginCredentials credentials, bool useRememberedSecrets)
    {
        if (!useRememberedSecrets)
        {
            return credentials;
        }

        return credentials with
        {
            Password = string.IsNullOrEmpty(credentials.Password) ? _secrets.TryRead(PasswordKey) : credentials.Password,
            ApiKey = string.IsNullOrEmpty(credentials.ApiKey) ? _secrets.TryRead(ApiKeyKey) : credentials.ApiKey,
            CertificatePassword = string.IsNullOrEmpty(credentials.CertificatePassword)
                ? _secrets.TryRead(CertificatePasswordKey)
                : credentials.CertificatePassword,
        };
    }

    private void Remember(FubonLoginCredentials credentials)
    {
        if (!string.IsNullOrEmpty(credentials.Password))
        {
            _secrets.Save(PasswordKey, credentials.Password);
        }

        if (!string.IsNullOrEmpty(credentials.ApiKey))
        {
            _secrets.Save(ApiKeyKey, credentials.ApiKey);
        }

        if (!string.IsNullOrEmpty(credentials.CertificatePassword))
        {
            _secrets.Save(CertificatePasswordKey, credentials.CertificatePassword);
        }
    }

    private bool HasRememberedSecret() =>
        _secrets.TryRead(PasswordKey) is not null
        || _secrets.TryRead(ApiKeyKey) is not null
        || _secrets.TryRead(CertificatePasswordKey) is not null;

    private FubonSessionStatus Set(FubonSessionStatus status)
    {
        lock (_gate)
        {
            _status = status;
            return status;
        }
    }

    private static FubonSessionStatus Logged(
        FubonLinkState state,
        string? message,
        FubonLoginCredentials credentials,
        IReadOnlyList<FubonTradingAccount> accounts,
        string? active,
        bool remembered) => new(
        state,
        message,
        credentials.Environment,
        credentials.Method,
        Mask(credentials.Account),
        active,
        accounts,
        remembered);

    private static string? PreferFutures(IReadOnlyList<FubonTradingAccount> accounts) =>
        accounts.FirstOrDefault(account => account.AccountType.Equals("futopt", StringComparison.OrdinalIgnoreCase))?.Account
        ?? accounts.FirstOrDefault()?.Account;

    internal static string Mask(string account)
    {
        if (account.Length <= 4)
        {
            return "****";
        }

        return account[..3] + new string('*', account.Length - 4) + account[^1];
    }
}
