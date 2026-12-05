using System.Text.Json;
using AlgoTrader.Application.Abstractions;

namespace AlgoTrader.Application.Execution;

public sealed class LiveAuditLog : ILiveAuditLog
{
    private readonly Lock _gate = new();
    private readonly Lock _file = new();
    private readonly Queue<AuditEntry> _entries = new();
    private readonly int _capacity;
    private readonly string? _path;

    public LiveAuditLog(int capacity = 2000, string? path = null)
    {
        _capacity = Math.Max(1, capacity);
        _path = string.IsNullOrWhiteSpace(path) ? null : path;
    }

    public void Append(string kind, string detail)
    {
        var entry = new AuditEntry(DateTimeOffset.UtcNow, kind, detail);
        lock (_gate)
        {
            _entries.Enqueue(entry);
            while (_entries.Count > _capacity)
            {
                _entries.Dequeue();
            }
        }

        Persist(entry);
    }

    public IReadOnlyList<AuditEntry> Recent(int take = 200)
    {
        lock (_gate)
        {
            return _entries.Reverse().Take(Math.Max(1, take)).ToArray();
        }
    }

    private void Persist(AuditEntry entry)
    {
        if (_path is null)
        {
            return;
        }

        try
        {
            var directory = Path.GetDirectoryName(_path);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            var line = JsonSerializer.Serialize(entry) + Environment.NewLine;
            lock (_file)
            {
                File.AppendAllText(_path, line);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }
}
