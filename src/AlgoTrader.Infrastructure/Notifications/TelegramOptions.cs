namespace AlgoTrader.Infrastructure.Notifications;

public sealed class TelegramOptions
{
    public const string SectionName = "Telegram";

    public bool Enabled { get; init; }

    public string? BotToken { get; init; }

    public string? ChatId { get; init; }
}