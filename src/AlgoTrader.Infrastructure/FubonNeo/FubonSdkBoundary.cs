namespace AlgoTrader.Infrastructure.FubonNeo;

/// <summary>
/// Namespaces that belong to the Fubon SDK. Architecture tests reject them
/// everywhere except this folder.
/// </summary>
public static class FubonSdkBoundary
{
    public static readonly string[] ForbiddenNamespaces =
    [
        "Fubon.SDK",
        "Fubon.Sdk",
        "FubonNeo.Sdk",
        "Fubon.Neo.Sdk",
    ];
}
