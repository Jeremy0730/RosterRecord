using System.Net.Http.Json;
using System.Text.Json;
using RosterRecord.Models;

namespace RosterRecord.Services;

public sealed class TelegramSendResult
{
    public int Attempted { get; init; }
    public int Succeeded { get; init; }
    public string? LastError { get; init; }
    public bool Ok => Succeeded > 0 && string.IsNullOrWhiteSpace(LastError) ||
                      (Attempted > 0 && Succeeded == Attempted);
}

public class TelegramNotificationService
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(20) };

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    public async Task<TelegramSendResult> SendReminderAsync(
        string title,
        string body,
        IEnumerable<TelegramBotConfig> bots,
        CancellationToken ct = default)
    {
        var targets = bots
            .Where(b => b.Enabled &&
                        !string.IsNullOrWhiteSpace(b.BotToken) &&
                        !string.IsNullOrWhiteSpace(b.ChatId))
            .ToList();

        if (targets.Count == 0)
            return new TelegramSendResult();

        var text = string.IsNullOrWhiteSpace(title)
            ? body
            : $"*{EscapeMarkdown(title)}*\n{EscapeMarkdown(body)}";

        var succeeded = 0;
        string? lastError = null;

        foreach (var bot in targets)
        {
            var label = string.IsNullOrWhiteSpace(bot.Label) ? bot.ChatId : bot.Label;
            try
            {
                await SendMessageAsync(bot.BotToken.Trim(), bot.ChatId.Trim(), text, ct);
                succeeded++;
            }
            catch (Exception ex)
            {
                lastError = ex.Message;
                System.Diagnostics.Debug.WriteLine($"Telegram push failed ({label}): {ex}");
            }
        }

        return new TelegramSendResult
        {
            Attempted = targets.Count,
            Succeeded = succeeded,
            LastError = succeeded == targets.Count ? null : lastError
        };
    }

    private static async Task SendMessageAsync(string token, string chatId, string text, CancellationToken ct)
    {
        var url = $"https://api.telegram.org/bot{token}/sendMessage";
        using var response = await Http.PostAsJsonAsync(
            url,
            new
            {
                chat_id = chatId,
                text,
                parse_mode = "Markdown",
                disable_web_page_preview = true
            },
            JsonOptions,
            ct);

        var body = await response.Content.ReadAsStringAsync(ct);
        ThrowIfTelegramFailed(response, body);
    }

    private static void ThrowIfTelegramFailed(HttpResponseMessage response, string body)
    {
        if (response.IsSuccessStatusCode)
        {
            try
            {
                using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(body) ? "{}" : body);
                if (doc.RootElement.TryGetProperty("ok", out var ok) &&
                    ok.ValueKind == JsonValueKind.True)
                    return;
            }
            catch
            {
                return;
            }
        }

        var detail = body;
        try
        {
            using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(body) ? "{}" : body);
            if (doc.RootElement.TryGetProperty("description", out var desc))
                detail = desc.GetString() ?? body;
        }
        catch
        {
            // ignore
        }

        throw new InvalidOperationException(
            string.IsNullOrWhiteSpace(detail)
                ? $"Telegram HTTP {(int)response.StatusCode}"
                : detail);
    }

    private static string EscapeMarkdown(string value) =>
        value
            .Replace("\\", "\\\\", StringComparison.Ordinal)
            .Replace("_", "\\_", StringComparison.Ordinal)
            .Replace("*", "\\*", StringComparison.Ordinal)
            .Replace("[", "\\[", StringComparison.Ordinal)
            .Replace("`", "\\`", StringComparison.Ordinal);
}
