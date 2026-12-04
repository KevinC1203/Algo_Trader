namespace AlgoTrader.Infrastructure.PowerLanguage;

/// <summary>
/// <c>PowerLanguage:Engine</c> selects the study compiler and the backtest route.
/// <see cref="Pl2cs"/> is the default. <see cref="Legacy"/> keeps the Batch-1 interpreter.
/// </summary>
public sealed class PowerLanguageEngineOptions
{
    public const string SectionName = "PowerLanguage";

    public const string Pl2cs = "Pl2cs";

    public const string Legacy = "Legacy";

    public string Engine { get; init; } = Pl2cs;

    public static bool UseLegacy(string? engine) =>
        string.Equals(engine, Legacy, StringComparison.OrdinalIgnoreCase);
}
