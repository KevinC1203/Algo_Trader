using AlgoTrader.Application.Abstractions;

namespace AlgoTrader.Infrastructure.Notifications;

public sealed class LoggingNotificationService : INotificationService
{
    private readonly Lock _gate = new();
    private readonly List<Notification> _history = [];

    public string ChannelName => "log";

    public IReadOnlyList<Notification> History
    {
        get
        {
            lock (_gate)
            {
                return _history.ToArray();
            }
        }
    }

    public Task NotifyAsync(Notification notification, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_gate)
        {
            _history.Add(notification);
        }

        return Task.CompletedTask;
    }
}
