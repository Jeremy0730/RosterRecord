namespace RosterRecord.Models;

public class TelegramBotConfig
{
    public bool IsEnabled { get; set; } = true;
    public string BotToken { get; set; } = string.Empty;
    public string ChatId { get; set; } = string.Empty;
    public string? Label { get; set; }
}
