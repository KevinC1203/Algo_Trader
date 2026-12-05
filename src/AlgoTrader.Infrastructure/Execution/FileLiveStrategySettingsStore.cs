using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AlgoTrader.Application.Abstractions;

namespace AlgoTrader.Infrastructure.Execution;

public sealed class FileLiveStrategySettingsStore : ILiveStrategySettingsStore
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly Lock _gate = new();
    private readonly string _root;

    public FileLiveStrategySettingsStore(string root)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        _root = root;
        Directory.CreateDirectory(_root);
    }

    public LiveStrategySettings Get(string strategyId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(strategyId);
        var path = PathFor(strategyId);
        lock (_gate)
        {
            if (!File.Exists(path))
            {
                return LiveStrategySettings.Default(strategyId);
            }

            var stored = JsonSerializer.Deserialize<LiveStrategySettings>(File.ReadAllText(path), Json);
            return stored ?? LiveStrategySettings.Default(strategyId);
        }
    }

    public LiveStrategySettings Save(LiveStrategySettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var path = PathFor(settings.StrategyId);
        var json = JsonSerializer.Serialize(settings, Json);
        lock (_gate)
        {
            Directory.CreateDirectory(_root);
            var temp = path + ".tmp";
            File.WriteAllText(temp, json);
            File.Move(temp, path, overwrite: true);
        }

        return settings;
    }

    private string PathFor(string strategyId)
    {
        var safe = new string(strategyId.Select(ch => char.IsAsciiLetterOrDigit(ch) || ch is '-' or '_' ? ch : '_').ToArray());
        if (string.IsNullOrEmpty(safe))
        {
            safe = "strategy";
        }

        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(strategyId)))[..8];
        return Path.Combine(_root, $"{safe}-{hash}.json");
    }
}
