using AlgoTrader.Application.Abstractions;
using Microsoft.Extensions.Options;

namespace AlgoTrader.Infrastructure.FubonNeo;

/// <summary>
/// Does not open a brokerage session. Missing credentials and a missing SDK both
/// report a failed authentication so the smoke test can run without Kevin's secrets.
/// </summary>
public sealed class FubonNeoSession : IFubonSession
{
    private readonly FubonNeoOptions _options;

    public FubonNeoSession(IOptions<FubonNeoOptions> options)
    {
        _options = options.Value;
    }

    public Task<FubonLoginResult> LoginAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var live = string.Equals(_options.Mode, "Live", StringComparison.OrdinalIgnoreCase);
        if (!live || !_options.HasCredentials)
        {
            return Task.FromResult(new FubonLoginResult(
                _options.HasCredentials,
                false,
                "Fubon test-environment login was not attempted. Set FubonNeo:Mode to Live and supply PersonalId, Password, and CertificatePath. Kevin needs to verify the live session."));
        }

        return Task.FromResult(new FubonLoginResult(
            true,
            false,
            "Credentials are present, but the Fubon SDK is not linked in the adapter. Login was not sent. Kevin needs to verify the live session."));
    }
}
