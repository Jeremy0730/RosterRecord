using System.Globalization;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using RosterRecord.Models;

namespace RosterRecord.Services;

public sealed class TelegramSendResult
{
    public int Attempted { get; init; }
    public int Succeeded { get; init; }
    public IReadOnlyList<string> Errors { get; init; } = [];

    public bool AllSucceeded => Attempted > 0 && Succeeded == Attempted && Errors.Count == 0;
}

public class TelegramNotificationService
{
    private readonly HttpClient _httpClient;

    public TelegramNotificationService()
    {
        // Dedicated client so Gemini's 90s timeout / headers cannot affect reminder pushes.
        // Manual JSON (not PostAsJsonAsync + DTO) so Release trimming cannot empty the payload.
        _httpClient = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
    }

    public async Task<TelegramSendResult> SendReminderAsync(
        string title,
        string message,
        bool masterEnabled,
        IEnumerable<TelegramBotConfig> bots,
        CancellationToken cancellationToken = default)
    {
        if (!masterEnabled)
            return new TelegramSendResult();

        var text = ComposeText(title, message);

        var errors = new List<string>();
        var attempted = 0;
        var succeeded = 0;

        foreach (var bot in bots)
        {
            if (!bot.IsEnabled ||
                string.IsNullOrWhiteSpace(bot.BotToken) ||
                string.IsNullOrWhiteSpace(bot.ChatId))
                continue;

            attempted++;
            var label = string.IsNullOrWhiteSpace(bot.Label) ? bot.ChatId.Trim() : bot.Label.Trim();
            try
            {
                await SendMessageAsync(bot.BotToken, bot.ChatId, text, cancellationToken);
                succeeded++;
            }
            catch (Exception ex)
            {
                errors.Add($"{label}: {ex.Message}");
                System.Diagnostics.Debug.WriteLine($"Telegram push failed ({label}): {ex}");
            }
        }

        return new TelegramSendResult
        {
            Attempted = attempted,
            Succeeded = succeeded,
            Errors = errors
        };
    }

    public static string ComposeText(string? title, string? message)
    {
        var text = string.IsNullOrWhiteSpace(title)
            ? message ?? string.Empty
            : string.IsNullOrWhiteSpace(message) ? title : $"{title}\n{message}";
        text = text.Trim();
        return string.IsNullOrWhiteSpace(text) ? "Roster reminder" : text;
    }

    public async Task SendMessageAsync(
        string botToken,
        string chatId,
        string text,
        CancellationToken cancellationToken = default)
    {
        botToken = NormalizeToken(botToken);
        chatId = chatId.Trim();
        if (string.IsNullOrWhiteSpace(botToken) || string.IsNullOrWhiteSpace(chatId))
            throw new InvalidOperationException("Bot Token 或 Chat ID 为空。");

        Exception? last = null;
        for (var attempt = 0; attempt < 2; attempt++)
        {
            try
            {
                await SendOnceAsync(botToken, chatId, text, cancellationToken);
                return;
            }
            catch (HttpRequestException ex) when (attempt == 0)
            {
                last = ex;
                await Task.Delay(800, cancellationToken);
            }
            catch (TaskCanceledException ex) when (attempt == 0 && !cancellationToken.IsCancellationRequested)
            {
                last = ex;
                await Task.Delay(800, cancellationToken);
            }
        }

        throw last ?? new InvalidOperationException("Telegram 请求失败。");
    }

    private async Task SendOnceAsync(
        string botToken,
        string chatId,
        string text,
        CancellationToken cancellationToken)
    {
        var url = $"https://api.telegram.org/bot{botToken}/sendMessage";
        var chatIdJson = long.TryParse(chatId, NumberStyles.Integer, CultureInfo.InvariantCulture, out var id)
            ? id.ToString(CultureInfo.InvariantCulture)
            : JsonSerializer.Serialize(chatId);
        var json = $"{{\"chat_id\":{chatIdJson},\"text\":{JsonSerializer.Serialize(text)},\"disable_web_page_preview\":true}}";

        using var content = new StringContent(json, Encoding.UTF8, "application/json");
        using var response = await _httpClient.PostAsync(url, content, cancellationToken);
        var body = await response.Content.ReadAsStringAsync(cancellationToken);
        ThrowIfTelegramFailed(response, body);
    }

    private static void ThrowIfTelegramFailed(HttpResponseMessage response, string body)
    {
        try
        {
            using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(body) ? "{}" : body);
            var root = doc.RootElement;
            if (root.TryGetProperty("ok", out var ok) && ok.ValueKind == JsonValueKind.True)
                return;

            var description = root.TryGetProperty("description", out var desc)
                ? desc.GetString()
                : null;
            throw new InvalidOperationException(
                string.IsNullOrWhiteSpace(description)
                    ? $"HTTP {(int)response.StatusCode}"
                    : description);
        }
        catch (JsonException)
        {
            if (response.IsSuccessStatusCode)
                return;

            throw new InvalidOperationException($"HTTP {(int)response.StatusCode}");
        }
    }

    internal static string NormalizeToken(string token)
    {
        token = token.Trim().Replace(" ", string.Empty, StringComparison.Ordinal);
        if (token.StartsWith("bot", StringComparison.OrdinalIgnoreCase) &&
            token.Length > 3 &&
            token.Contains(':'))
        {
            var rest = token[3..];
            if (rest.Contains(':'))
                token = rest;
        }

        return token;
    }
}
