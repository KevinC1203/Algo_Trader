using AlgoTrader.Application.Abstractions;

namespace AlgoTrader.Infrastructure.Monitoring;

/// <summary>
/// Read-only hook for the Tailscale mobile monitor.
/// A phone client sends <c>X-AlgoTrader-Access: read-only</c>. The desktop app omits it.
/// <see cref="MonitorAccessContext.ForceReadOnly"/> locks the whole server when configured.
/// A later policy can require Tailscale identity headers without changing the middleware.
/// </summary>
public sealed class HeaderMonitorAccessPolicy : IMonitorAccessPolicy
{
    public const string HeaderName = "X-AlgoTrader-Access";
    public const string ReadOnlyValue = "read-only";

    public bool IsReadOnly(MonitorAccessContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (context.ForceReadOnly)
        {
            return true;
        }

        foreach (var pair in context.Headers)
        {
            if (pair.Key.Equals(HeaderName, StringComparison.OrdinalIgnoreCase) &&
                pair.Value.Equals(ReadOnlyValue, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }
}
