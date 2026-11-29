namespace AlgoTrader.Infrastructure.FubonNeo;

public sealed class FubonNeoOptions
{
    public const string SectionName = "FubonNeo";

    /// <summary>Official SDK generation this port is written against.</summary>
    public string ApiVersion { get; set; } = "2.5.0";

    /// <summary>SampleData or Live. Live stays degraded until credentials and the SDK are attached.</summary>
    public string Mode { get; set; } = "SampleData";

    public string? PersonalId { get; set; }

    public string? Password { get; set; }

    public string? CertificatePath { get; set; }

    /// <summary>
    /// Optional absolute path to FubonNeo.dll when not using a PackageReference.
    /// Overrides <c>ALGOTRADER_FUBON_SDK_DLL</c> only when set.
    /// </summary>
    public string? SdkAssemblyPath { get; set; }

    /// <summary>First integer passed to the test-environment <c>FubonSDK</c> constructor (default 30).</summary>
    public int TestConstructorArg1 { get; set; } = 30;

    /// <summary>Second integer for test <c>FubonSDK</c> (official samples often use 2, not 3).</summary>
    public int TestConstructorArg2 { get; set; } = 2;

    /// <summary>Test WebSocket URL; defaults to <see cref="FubonSdkGateway.TestSocket"/>.</summary>
    public string? TestWebSocketUrl { get; set; }

    public bool HasCredentials =>
        !string.IsNullOrWhiteSpace(PersonalId)
        && !string.IsNullOrWhiteSpace(Password)
        && !string.IsNullOrWhiteSpace(CertificatePath);
}
