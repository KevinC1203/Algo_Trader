using AlgoTrader.Application.Abstractions;

namespace AlgoTrader.Application.PowerLanguage;

public sealed record StrategyImportRequest(
    string FileName,
    string Content,
    string? Name = null,
    string? Symbol = null,
    string? Timeframe = null,
    string? Language = null);

public sealed record StrategyImportResult(
    bool Success,
    string? StrategyId,
    string? Name,
    IReadOnlyList<string> Diagnostics,
    Func<IStrategy>? CreateStrategy,
    Func<IReadOnlyDictionary<string, double>, IStrategy>? CreateWithInputs = null)
{
    public static StrategyImportResult Failed(IReadOnlyList<string> diagnostics) =>
        new(false, null, null, diagnostics, null);
}

/// <summary>Turns a source file into an <see cref="IStrategy"/> factory. PowerLanguage and Pine each have an implementation.</summary>
public interface IStrategyImporter
{
    bool CanImport(string fileName);

    Task<StrategyImportResult> ImportAsync(StrategyImportRequest request, CancellationToken cancellationToken = default);
}

/// <summary>
/// Pine Script enters through pine2py's JSON IR (<c>pine2py ir file.pine -o out.ir.json</c>).
/// The IR document, format <c>pine2py-ir</c> version 1, is the engine boundary.
/// </summary>
public interface IPineScriptImporter : IStrategyImporter
{
    Task<StrategyImportResult> ImportIrAsync(string irJson, string? name, CancellationToken cancellationToken = default);
}
