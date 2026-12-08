using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using RosterRecord.Models;

namespace RosterRecord.Services;

public sealed record RelayReminder(int Id, DateTimeOffset At, string Text);

/// <summary>
/// Uploads upcoming reminders to the NAS relay (reminder-relay.py in the roster-sign container),
/// which sends the Telegram messages on time. iOS never wakes the app when a local notification
/// fires, so the app cannot send Telegram itself there.
/// </summary>
public class ReminderRelayService
{
    private const string DeviceIdKey = "relay_device_id";
    private const string SyncedHashKey = "relay_synced_hash";
    private const string PendingHashKey = "relay_pending_hash";
    private static readonly string PendingFile = Path.Combine(FileSystem.AppDataDirectory, "relay_pending.json");

    private readonly HttpClient _httpClient = new() { Timeout = TimeSpan.FromSeconds(8) };
    private readonly SemaphoreSlim _gate = new(1, 1);

    public static bool IsConfigured(AppSettings settings) =>
        !string.IsNullOrWhiteSpace(settings.RelayUrl) && !string.IsNullOrWhiteSpace(settings.RelayToken);

    /// <summary>True when the NAS holds the current reminder list, so the app must not push Telegram itself.</summary>
    public static bool HandlesTelegram(AppSettings settings)
    {
        if (!IsConfigured(settings))
            return false;
        var pending = Preferences.Default.Get(PendingHashKey, string.Empty);
        return pending.Length > 0 && pending == Preferences.Default.Get(SyncedHashKey, string.Empty);
    }

    /// <summary>Saves the list as pending and tries to upload it. Never throws.</summary>
    public async Task SyncAsync(AppSettings settings, IReadOnlyList<RelayReminder> reminders)
    {
        if (!IsConfigured(settings))
        {
            Preferences.Default.Remove(PendingHashKey);
            return;
        }

        var json = BuildPayload(settings, reminders);
        var hash = Hash(settings.RelayUrl! + "\n" + json);
        try
        {
            await File.WriteAllTextAsync(PendingFile, json);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Relay pending save failed: {ex}");
        }
        Preferences.Default.Set(PendingHashKey, hash);
        await UploadAsync(settings.RelayUrl!, settings.RelayToken!, json, hash);
    }

    /// <summary>Uploads the last list again if it never reached the NAS (e.g. phone was away from home).</summary>
    public async Task RetryPendingAsync(AppSettings settings)
    {
        if (!IsConfigured(settings) || HandlesTelegram(settings) || !File.Exists(PendingFile))
            return;
        try
        {
            var json = await File.ReadAllTextAsync(PendingFile);
            await UploadAsync(settings.RelayUrl!, settings.RelayToken!, json, Preferences.Default.Get(PendingHashKey, string.Empty));
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Relay retry failed: {ex}");
        }
    }

    /// <summary>Checks address and token. Returns null when OK, otherwise an error message.</summary>
    public async Task<string?> TestAsync(string url, string token)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, BuildUri(url, "/api/health"));
            request.Headers.TryAddWithoutValidation("Authorization", $"Bearer {token.Trim()}");
            using var response = await _httpClient.SendAsync(request);
            if (response.IsSuccessStatusCode)
                return null;
            return response.StatusCode == System.Net.HttpStatusCode.Unauthorized
                ? "401"
                : $"HTTP {(int)response.StatusCode}";
        }
        catch (Exception ex)
        {
            return ex.Message;
        }
    }

    private async Task UploadAsync(string url, string token, string json, string hash)
    {
        await _gate.WaitAsync();
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, BuildUri(url, "/api/reminders"))
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json")
            };
            request.Headers.TryAddWithoutValidation("Authorization", $"Bearer {token.Trim()}");
            using var response = await _httpClient.SendAsync(request);
            // Only mark synced if nothing newer was queued meanwhile.
            if (response.IsSuccessStatusCode && Preferences.Default.Get(PendingHashKey, string.Empty) == hash)
                Preferences.Default.Set(SyncedHashKey, hash);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Relay upload failed: {ex.Message}");
        }
        finally
        {
            _gate.Release();
        }
    }

    private static Uri BuildUri(string baseUrl, string path)
    {
        baseUrl = baseUrl.Trim().TrimEnd('/');
        if (!baseUrl.Contains("://", StringComparison.Ordinal))
            baseUrl = "http://" + baseUrl;
        return new Uri(baseUrl + path);
    }

    // Manual JSON (no DTO serialization) so Release trimming cannot drop properties.
    private static string BuildPayload(AppSettings settings, IReadOnlyList<RelayReminder> reminders)
    {
        var sb = new StringBuilder();
        sb.Append("{\"device\":").Append(JsonSerializer.Serialize(DeviceId()));
        sb.Append(",\"deviceName\":").Append(JsonSerializer.Serialize(SafeDeviceName()));
        sb.Append(",\"bots\":[");
        var first = true;
        if (settings.TelegramReminderEnabled)
        {
            foreach (var bot in settings.TelegramBots)
            {
                if (!bot.Enabled || string.IsNullOrWhiteSpace(bot.BotToken) || string.IsNullOrWhiteSpace(bot.ChatId))
                    continue;
                if (!first) sb.Append(',');
                first = false;
                sb.Append("{\"token\":").Append(JsonSerializer.Serialize(NormalizeToken(bot.BotToken)))
                  .Append(",\"chatId\":").Append(JsonSerializer.Serialize(bot.ChatId.Trim())).Append('}');
            }
        }
        sb.Append("],\"reminders\":[");
        first = true;
        foreach (var r in reminders)
        {
            if (!first) sb.Append(',');
            first = false;
            sb.Append("{\"id\":").Append(r.Id)
              .Append(",\"at\":").Append(r.At.ToUnixTimeSeconds())
              .Append(",\"text\":").Append(JsonSerializer.Serialize(r.Text)).Append('}');
        }
        sb.Append("]}");
        return sb.ToString();
    }

    /// <summary>Plain text sent by the NAS (no Markdown): title on the first line, details below.</summary>
    public static string ComposeText(string? title, string? message)
    {
        var text = string.IsNullOrWhiteSpace(title)
            ? message ?? string.Empty
            : string.IsNullOrWhiteSpace(message) ? title : $"{title}\n{message}";
        text = text.Trim();
        return string.IsNullOrWhiteSpace(text) ? "Roster reminder" : text;
    }

    private static string NormalizeToken(string token)
    {
        token = token.Trim().Replace(" ", string.Empty, StringComparison.Ordinal);
        if (token.StartsWith("bot", StringComparison.OrdinalIgnoreCase) && token.Length > 3 && token[3..].Contains(':'))
            token = token[3..];
        return token;
    }

    private static string DeviceId()
    {
        var id = Preferences.Default.Get(DeviceIdKey, string.Empty);
        if (string.IsNullOrEmpty(id))
        {
            id = Guid.NewGuid().ToString("N");
            Preferences.Default.Set(DeviceIdKey, id);
        }
        return id;
    }

    private static string SafeDeviceName()
    {
        try { return DeviceInfo.Current.Name ?? string.Empty; }
        catch { return string.Empty; }
    }

    private static string Hash(string s) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(s)));
}
