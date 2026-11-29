using System.Net.Http.Json;
using AlgoTrader.Application.Abstractions;
using AlgoTrader.Application.Notifications;
using Microsoft.Extensions.Options;

namespace AlgoTrader.Infrastructure.Notifications;

/// <summary>Telegram Bot API channel. Sends only when <see cref="TelegramOptions.Enabled"/> is true.</summary>
public sealed class TelegramNotificationService : INotificationService
{
    public const string HttpClientName = "telegram";

    private readonly IHttpClientFactory? _httpClientFactory;
    private readonly TelegramOptions _options;

    public TelegramNotificationService(IOptions<TelegramOptions> options)
        : this(null, options.Value)
    {
    }

    public TelegramNotificationService(IHttpClientFactory? httpClientFactory, TelegramOptions options)
    {
        _httpClientFactory = httpClientFactory;
        _options = options;
    }

    public TelegramNotificationService(string? botToken = null, string? chatId = null)
        : this(null, new TelegramOptions { BotToken = botToken, ChatId = chatId, Enabled = false })
    {
    }

    public string ChannelName => "telegram";

    public string? LastSkipReason { get; private set; }

    public string? LastFormattedBody { get; private set; }

    public bool LastSendAttempted { get; private set; }

    public Task NotifyAsync(Notification notification, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(notification);
        LastFormattedBody = TelegramMessageFormatter.Format(notification);
        LastSendAttempted = false;
        var token = _options.BotToken;
        var chatId = _options.ChatId;
        if (!_options.Enabled || string.IsNullOrWhiteSpace(token) || string.IsNullOrWhiteSpace(chatId))
        {
            LastSkipReason = "Telegram bot token, chat id, or Enabled flag is not configured.";
            return Task.CompletedTask;
        }

        if (_httpClientFactory is null)
        {
            LastSkipReason = "HttpClientFactory is not registered.";
            return Task.CompletedTask;
        }

        LastSendAttempted = true;
        var client = _httpClientFactory.CreateClient(HttpClientName);
        var url = $"https://api.telegram.org/bot{token}/sendMessage";
        var body = new { chat_id = chatId, text = LastFormattedBody, parse_mode = "Markdown" };
        return SendAsync(client, url, body, cancellationToken);
    }

    private async Task SendAsync(HttpClient client, string url, object body, CancellationToken cancellationToken)
    {
        try
        {
            var response = await client.PostAsJsonAsync(url, body, cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                var payload = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
                LastSkipReason = $"Telegram HTTP {response.StatusCode}: {payload}";
                return;
            }

            LastSkipReason = null;
        }
        catch (Exception ex)
        {
            LastSkipReason = ex.Message;
        }
    }
}