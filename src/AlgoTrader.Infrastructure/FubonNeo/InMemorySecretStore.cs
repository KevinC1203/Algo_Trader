using AlgoTrader.Application.Abstractions;

namespace AlgoTrader.Infrastructure.FubonNeo;

/// <summary>Process-memory secret store. Nothing is written to disk, appsettings, or SQLite.</summary>
public sealed class InMemorySecretStore : ISecretStore
{
    private readonly Dictionary<string, string> _values = new(StringComparer.Ordinal);

    public bool IsPersistent => false;

    public void Save(string key, string secret)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        _values[key] = secret;
    }

    public string? TryRead(string key) => _values.TryGetValue(key, out var secret) ? secret : null;

    public void Delete(string key) => _values.Remove(key);
}
