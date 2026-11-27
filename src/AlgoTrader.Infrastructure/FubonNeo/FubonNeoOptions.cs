namespace AlgoTrader.Infrastructure.FubonNeo;

public sealed class FubonNeoOptions
{
    public const string SectionName = "FubonNeo";

    /// <summary>Official SDK generation this port is written against.</summary>
    public string ApiVersion { get; set; } = "2.5.0";

    /// <summary>SampleData or Live. Live stays degraded until credentials and the SDK are attached.</summary>
    public string Mode { get; set; } = "SampleData";
}
