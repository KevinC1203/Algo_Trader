using AlgoTrader.Application.Abstractions;

namespace AlgoTrader.Application.Notifications;

public static class TelegramMessageFormatter
{
    public static string Format(Notification notification)
    {
        ArgumentNullException.ThrowIfNull(notification);
        var icon = notification.Severity switch
        {
            "error" => "‼️",
            "warn" => "⚠️",
            _ => "ℹ️",
        };
        return $"{icon} *{Escape(notification.Title)}*\n{Escape(notification.Body)}\n_{notification.Timestamp:yyyy-MM-dd HH:mm:ss zzz}_";
    }

    private static string Escape(string text) => text.Replace("*", "\\*", StringComparison.Ordinal);
}