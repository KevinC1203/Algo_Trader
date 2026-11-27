using AlgoTrader.Application.Abstractions;
using AlgoTrader.Infrastructure.Monitoring;

namespace AlgoTrader.Server;

/// <summary>
/// Blocks mutating REST calls when the request is in read-only monitoring mode.
/// SignalR negotiate stays open so a Tailscale client can subscribe to the hub.
/// </summary>
public sealed class ReadOnlyMonitoringMiddleware
{
    private readonly RequestDelegate _next;

    public ReadOnlyMonitoringMiddleware(RequestDelegate next)
    {
        _next = next;
    }

    public async Task InvokeAsync(HttpContext context, IMonitorAccessPolicy policy, IConfiguration configuration)
    {
        var headers = context.Request.Headers.ToDictionary(h => h.Key, h => h.Value.ToString(), StringComparer.OrdinalIgnoreCase);
        if (context.Request.Query.TryGetValue("access", out var access) &&
            access.ToString().Equals(HeaderMonitorAccessPolicy.ReadOnlyValue, StringComparison.OrdinalIgnoreCase))
        {
            headers[HeaderMonitorAccessPolicy.HeaderName] = HeaderMonitorAccessPolicy.ReadOnlyValue;
        }

        var force = configuration.GetValue("Monitoring:ForceReadOnly", false);
        var readOnly = policy.IsReadOnly(new MonitorAccessContext(context.Request.Method, context.Request.Path, headers, force));
        context.Items["AlgoTrader.ReadOnly"] = readOnly;

        if (readOnly && IsBlocked(context.Request))
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            await context.Response.WriteAsJsonAsync(new
            {
                error = "This session is read-only. Mobile monitoring can view strategies, bars, and signals.",
                mode = "read-only",
            });
            return;
        }

        await _next(context);
    }

    private static bool IsBlocked(HttpRequest request)
    {
        if (HttpMethods.IsGet(request.Method) || HttpMethods.IsHead(request.Method) || HttpMethods.IsOptions(request.Method))
        {
            return false;
        }

        if (request.Path.StartsWithSegments("/hubs"))
        {
            return false;
        }

        return true;
    }
}
