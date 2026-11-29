using AlgoTrader.Application.Abstractions;

namespace AlgoTrader.Infrastructure.Notifications;

/// <summary>Logs every notification and forwards to Telegram when configured.</summary>
public sealed class CompositeNotificationService : INotificationService
{
    private readonly LoggingNotificationService _log;
    private readonly TelegramNotificationService _telegram;

    public CompositeNotificationService(LoggingNotificationService log, TelegramNotificationService telegram)
    {
        _log = log;
        _telegram = telegram;
    }

    public string ChannelName => "composite";

    public async Task NotifyAsync(Notification notification, CancellationToken cancellationToken = default)
    {
        await _log.NotifyAsync(notification, cancellationToken).ConfigureAwait(false);
        await _telegram.NotifyAsync(notification, cancellationToken).ConfigureAwait(false);
    }
}