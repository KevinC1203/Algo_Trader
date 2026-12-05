using AlgoTrader.Application.Abstractions;

namespace AlgoTrader.Application.Execution;

public sealed class LiveAuditLog : ILiveAuditLog
{
    private readonly Lock _gate = new();
    private readonly Queue<AuditEntry> _entries = new();

    public void Append(string kind, string detail)
    {
        lock (_gate)
        {
            _entries.Enqueue(new AuditEntry(DateTimeOffset.UtcNow, kind, detail));
            while (_entries.Count > 500)
            {
                _entries.Dequeue();
            }
        }
    }

    public IReadOnlyList<AuditEntry> Recent(int take = 50)
    {
        lock (_gate)
        {
            return _entries.Reverse().Take(Math.Max(1, take)).ToArray();
        }
    }
}
