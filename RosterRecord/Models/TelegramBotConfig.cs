namespace RosterRecord.Models;

public class TelegramBotConfig
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");

    /// <summary>Optional display label.</summary>
    public string Label { get; set; } = string.Empty;

    public string BotToken { get; set; } = string.Empty;

    public string ChatId { get; set; } = string.Empty;

    public bool Enabled { get; set; } = true;
}
