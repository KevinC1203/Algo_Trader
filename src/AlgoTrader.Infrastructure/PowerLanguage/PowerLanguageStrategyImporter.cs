using AlgoTrader.Application.Abstractions;
using AlgoTrader.Application.PowerLanguage;

namespace AlgoTrader.Infrastructure.PowerLanguage;

public sealed class PowerLanguageStrategyImporter : IStrategyImporter
{
    private readonly IPowerLanguageCompiler _compiler;

    public PowerLanguageStrategyImporter(IPowerLanguageCompiler compiler)
    {
        _compiler = compiler;
    }

    public bool CanImport(string fileName)
    {
        var extension = Path.GetExtension(fileName);
        return extension.Equals(".txt", StringComparison.OrdinalIgnoreCase) ||
               extension.Equals(".el", StringComparison.OrdinalIgnoreCase) ||
               extension.Equals(".els", StringComparison.OrdinalIgnoreCase) ||
               extension.Equals(".pla", StringComparison.OrdinalIgnoreCase);
    }

    public async Task<StrategyImportResult> ImportAsync(StrategyImportRequest request, CancellationToken cancellationToken = default)
    {
        var name = Path.GetFileNameWithoutExtension(request.FileName);
        var compiled = await _compiler.CompileAsync(new PowerLanguageSource(name, request.Content, request.FileName), cancellationToken);
        if (!compiled.Success || compiled.CreateStrategy is null)
        {
            return StrategyImportResult.Failed(compiled.Diagnostics);
        }

        var id = name.ToLowerInvariant().Replace(' ', '-');
        return new StrategyImportResult(true, id, compiled.GeneratedStrategyName, compiled.Diagnostics, compiled.CreateStrategy, compiled.CreateWithInputs);
    }
}
