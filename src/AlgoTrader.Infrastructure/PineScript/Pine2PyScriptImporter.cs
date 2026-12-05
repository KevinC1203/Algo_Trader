using System.Diagnostics;
using System.Text.Json;
using AlgoTrader.Application.Abstractions;
using AlgoTrader.Application.PowerLanguage;
using AlgoTrader.Domain.Trading;

namespace AlgoTrader.Infrastructure.PineScript;

public sealed class Pine2PyOptions
{
    public const string SectionName = "Pine2Py";

    /// <summary>Executable or <c>python -m pine2py</c> split on spaces. Default is <c>pine2py</c>.</summary>
    public string Command { get; set; } = "pine2py";
}

/// <summary>
/// Imports a Pine strategy by asking pine2py for JSON IR, then adapting that IR into <see cref="IStrategy"/>.
/// Tests can pass an IR document directly through <see cref="ImportIrAsync"/>.
/// </summary>
public sealed class Pine2PyScriptImporter : IPineScriptImporter
{
    private readonly Pine2PyOptions _options;

    public Pine2PyScriptImporter(Microsoft.Extensions.Options.IOptions<Pine2PyOptions> options)
    {
        _options = options.Value;
    }

    public bool CanImport(string fileName) =>
        Path.GetExtension(fileName).Equals(".pine", StringComparison.OrdinalIgnoreCase);

    public async Task<StrategyImportResult> ImportAsync(StrategyImportRequest request, CancellationToken cancellationToken = default)
    {
        var trimmed = request.Content.TrimStart();
        if (trimmed.StartsWith('{') && trimmed.Contains("pine2py-ir", StringComparison.Ordinal))
        {
            return await ImportIrAsync(request.Content, Path.GetFileNameWithoutExtension(request.FileName), cancellationToken);
        }

        var directory = Path.Combine(Path.GetTempPath(), "algotrader-pine-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var sourcePath = Path.Combine(directory, "strategy.pine");
            var irPath = Path.Combine(directory, "strategy.ir.json");
            await File.WriteAllTextAsync(sourcePath, request.Content, cancellationToken);
            var (ok, diagnostic) = await RunCliAsync(sourcePath, irPath, cancellationToken);
            if (!ok)
            {
                return StrategyImportResult.Failed([diagnostic]);
            }

            var json = await File.ReadAllTextAsync(irPath, cancellationToken);
            var imported = await ImportIrAsync(json, Path.GetFileNameWithoutExtension(request.FileName), cancellationToken);
            if (!imported.Success || imported.CreateStrategy is null)
            {
                return imported;
            }

            var title = imported.Name ?? Path.GetFileNameWithoutExtension(request.FileName);
            Func<IStrategy> create = () => new Pine2PyHostedStrategy(title, request.Content, _options, json);
            return new StrategyImportResult(true, imported.StrategyId, title, imported.Diagnostics, create);
        }
        finally
        {
            try
            {
                Directory.Delete(directory, recursive: true);
            }
            catch (IOException)
            {
                // The temp tree is best-effort.
            }
        }
    }

    public Task<StrategyImportResult> ImportIrAsync(string irJson, string? name, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            using var document = JsonDocument.Parse(irJson);
            var root = document.RootElement;
            if (!root.TryGetProperty("format", out var format) || format.GetString() != "pine2py-ir")
            {
                return Task.FromResult(StrategyImportResult.Failed(["JSON is not a pine2py-ir document."]));
            }

            if (root.TryGetProperty("irVersion", out var irVersion) &&
                irVersion.ValueKind == JsonValueKind.Number &&
                irVersion.GetInt32() != 1)
            {
                return Task.FromResult(StrategyImportResult.Failed([$"pine2py IR version {irVersion.GetInt32()} is not supported. This host reads irVersion 1."]));
            }

            var title = name;
            if (root.TryGetProperty("declaration", out var declaration) &&
                declaration.TryGetProperty("args", out var args) &&
                args.ValueKind == JsonValueKind.Object &&
                args.TryGetProperty("title", out var titleElement))
            {
                title = titleElement.GetString() ?? title;
            }

            title ??= "Pine";
            var snapshot = root.Clone();
            Func<IStrategy> create = () => new PineIrStrategy(title, snapshot);
            return Task.FromResult(new StrategyImportResult(true, Slug(title), title, ["Adapted pine2py IR into IStrategy."], create));
        }
        catch (JsonException ex)
        {
            return Task.FromResult(StrategyImportResult.Failed([ex.Message]));
        }
    }

    private async Task<(bool Ok, string Diagnostic)> RunCliAsync(string sourcePath, string irPath, CancellationToken cancellationToken)
    {
        var parts = _options.Command.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0)
        {
            return (false, "Pine2Py:Command is empty.");
        }

        var start = new ProcessStartInfo
        {
            FileName = parts[0],
            RedirectStandardError = true,
            RedirectStandardOutput = true,
            UseShellExecute = false,
        };
        foreach (var part in parts.Skip(1))
        {
            start.ArgumentList.Add(part);
        }

        start.ArgumentList.Add("ir");
        start.ArgumentList.Add(sourcePath);
        start.ArgumentList.Add("-o");
        start.ArgumentList.Add(irPath);
        try
        {
            using var process = Process.Start(start);
            if (process is null)
            {
                return (false, $"Could not start '{_options.Command}'. Install pine2py or set Pine2Py:Command.");
            }

            var stderr = await process.StandardError.ReadToEndAsync(cancellationToken);
            await process.WaitForExitAsync(cancellationToken);
            if (process.ExitCode != 0 || !File.Exists(irPath))
            {
                var detail = string.IsNullOrWhiteSpace(stderr) ? $"pine2py exited {process.ExitCode}." : stderr.Trim();
                return (false, detail);
            }

            return (true, string.Empty);
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or FileNotFoundException)
        {
            return (false, $"pine2py is not installed locally ({ex.Message}). Set Pine2Py:Command to the CLI or a venv path.");
        }
    }

    private static string Slug(string title)
    {
        var chars = title.ToLowerInvariant().Select(ch => char.IsLetterOrDigit(ch) ? ch : '-').ToArray();
        return new string(chars).Trim('-');
    }
}

/// <summary>Executes a subset of pine2py IR: assignments, if, ta.sma, and strategy.entry/close.</summary>
public sealed class PineIrStrategy : StrategyBase
{
    private readonly JsonElement _module;
    private readonly Dictionary<int, double> _values = [];
    private readonly Dictionary<int, List<double>> _history = [];
    private IStrategyContext _context = null!;

    public PineIrStrategy(string name, JsonElement module)
    {
        Name = name;
        _module = module;
    }

    public override string Name { get; }

    public override string Description => "Pine Script strategy adapted from pine2py IR.";

    public override int MaxBarsBack(int dataStream) => dataStream == 1 ? 1 : 0;

    public override void OnBarClose(IStrategyContext context)
    {
        _context = context;
        if (_module.TryGetProperty("body", out var body))
        {
            ExecuteList(body);
        }

        if (_module.TryGetProperty("slots", out var slots))
        {
            foreach (var slot in slots.EnumerateArray())
            {
                var id = slot.GetProperty("id").GetInt32();
                var storage = slot.TryGetProperty("storage", out var kind) ? kind.GetString() : "local";
                if (storage is "series" or "persist" or "global")
                {
                    if (!_history.TryGetValue(id, out var series))
                    {
                        series = [];
                        _history[id] = series;
                    }

                    series.Add(_values.GetValueOrDefault(id));
                }
            }
        }
    }

    private void ExecuteList(JsonElement list)
    {
        foreach (var statement in list.EnumerateArray())
        {
            Execute(statement);
        }
    }

    private void Execute(JsonElement statement)
    {
        switch (statement.GetProperty("node").GetString())
        {
            case "Assign":
            case "Declare":
                _values[statement.GetProperty("slot").GetInt32()] = Eval(statement.GetProperty("value"));
                break;
            case "ExprStmt":
                Eval(statement.GetProperty("expr"));
                break;
            case "If":
                if (Eval(statement.GetProperty("cond")) != 0)
                {
                    ExecuteList(statement.GetProperty("body"));
                }
                else if (statement.TryGetProperty("orelse", out var orelse))
                {
                    ExecuteList(orelse);
                }

                break;
        }
    }

    private double Eval(JsonElement expr)
    {
        var node = expr.GetProperty("node").GetString();
        return node switch
        {
            "Const" => expr.GetProperty("value").ValueKind == JsonValueKind.Number
                ? expr.GetProperty("value").GetDouble()
                : expr.GetProperty("value").ValueKind == JsonValueKind.True ? 1 : 0,
            "Load" => _values.GetValueOrDefault(expr.GetProperty("slot").GetInt32()),
            "LoadHist" => History(expr.GetProperty("slot").GetInt32(), (int)Eval(expr.GetProperty("offset"))),
            "Builtin" => Builtin(expr.GetProperty("name").GetString() ?? string.Empty, 0),
            "BuiltinHist" => Builtin(expr.GetProperty("name").GetString() ?? string.Empty, (int)Eval(expr.GetProperty("offset"))),
            "BinOp" => Bin(expr),
            "Unary" => expr.GetProperty("op").GetString() == "not"
                ? Eval(expr.GetProperty("operand")) == 0 ? 1 : 0
                : -Eval(expr.GetProperty("operand")),
            "Call" => Call(expr),
            _ => double.NaN,
        };
    }

    private double Call(JsonElement call)
    {
        var name = call.GetProperty("name").GetString() ?? string.Empty;
        var args = call.GetProperty("args");
        if (name is "ta.sma" or "ta.ema")
        {
            var length = Math.Max(1, (int)Eval(args[1]));
            double sum = 0;
            for (var back = 0; back < length; back++)
            {
                sum += Builtin("close", back);
            }

            return sum / length;
        }

        if (name is "strategy.entry")
        {
            var id = args[0].GetProperty("value").GetString() ?? "Pine";
            var direction = args.GetArrayLength() > 1 ? args[1].GetProperty("name").GetString() : "strategy.long";
            if (direction?.Contains("short", StringComparison.OrdinalIgnoreCase) == true)
            {
                _context.SellShort(id, 1, OrderRequest.NextBarMarket());
            }
            else
            {
                _context.Buy(id, 1, OrderRequest.NextBarMarket());
            }

            return 0;
        }

        if (name is "strategy.close" or "strategy.close_all")
        {
            var id = args.GetArrayLength() > 0 && args[0].TryGetProperty("value", out var value) ? value.GetString() ?? "X" : "X";
            if (_context.MarketPosition == PositionSide.Short)
            {
                _context.BuyToCover(id, Math.Max(1, _context.CurrentContracts), OrderRequest.ThisBarOnClose());
            }
            else if (_context.MarketPosition == PositionSide.Long)
            {
                _context.Sell(id, Math.Max(1, _context.CurrentContracts), OrderRequest.ThisBarOnClose());
            }

            return 0;
        }

        return double.NaN;
    }

    private double Bin(JsonElement expr)
    {
        var left = Eval(expr.GetProperty("left"));
        var right = Eval(expr.GetProperty("right"));
        return expr.GetProperty("op").GetString() switch
        {
            "+" => left + right,
            "-" => left - right,
            "*" => left * right,
            "/" => right == 0 ? double.NaN : left / right,
            ">" => left > right ? 1 : 0,
            "<" => left < right ? 1 : 0,
            ">=" => left >= right ? 1 : 0,
            "<=" => left <= right ? 1 : 0,
            "==" => left == right ? 1 : 0,
            "!=" => left != right ? 1 : 0,
            _ => double.NaN,
        };
    }

    private double Builtin(string name, int barsBack)
    {
        try
        {
            return name switch
            {
                "close" => _context.Close(1, barsBack),
                "open" => _context.Open(1, barsBack),
                "high" => _context.High(1, barsBack),
                "low" => _context.Low(1, barsBack),
                "volume" => _context.Volume(1, barsBack),
                "strategy.long" => 1,
                "strategy.short" => -1,
                _ => double.NaN,
            };
        }
        catch (InvalidOperationException)
        {
            return double.NaN;
        }
    }

    private double History(int slot, int barsBack)
    {
        if (!_history.TryGetValue(slot, out var series) || barsBack <= 0 || barsBack > series.Count)
        {
            return _values.GetValueOrDefault(slot);
        }

        return series[^barsBack];
    }
}
