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

/// <summary>
/// Telegram channel. Phase 0 does not call the Bot API. Register this as
/// <see cref="INotificationService"/> once a bot token is configured.
/// </summary>
public sealed class TelegramNotificationService : INotificationService
{
    private readonly string? _botToken;
    private readonly string? _chatId;

    public TelegramNotificationService(string? botToken = null, string? chatId = null)
    {
        _botToken = botToken;
        _chatId = chatId;
    }

    public string ChannelName => "telegram";

    public string? LastSkipReason { get; private set; }

    public Task NotifyAsync(Notification notification, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(notification);
        LastSkipReason = string.IsNullOrWhiteSpace(_botToken) || string.IsNullOrWhiteSpace(_chatId)
            ? "Telegram bot token or chat id is not configured."
            : "Telegram delivery is planned. Phase 0 does not send network requests.";
        return Task.CompletedTask;
    }
}
