using System.Text.Json;
using RosterRecord.Models;

namespace RosterRecord.Data;

public class SettingsRepository
{
    private const string DefaultWageKey = "default_hourly_wage";
    private const string SaturdayWageKey = "saturday_hourly_wage";
    private const string SundayWageKey = "sunday_hourly_wage";
    private const string HolidayWageKey = "holiday_hourly_wage";
    private const string DateFormatKey = "date_format";
    private const string TimeFormatKey = "time_format";
    private const string LanguageKey = "language";
    private const string FirstDayOfWeekKey = "first_day_of_week";
    private const string ReminderEnabledKey = "reminder_enabled";
    private const string ReminderTimeKey = "reminder_time";
    private const string ReminderRulesKey = "reminder_rules_json";
    private const string HolidayRegionKey = "holiday_region";
    private const string PublicHolidaysKey = "public_holidays_json";
    private const string CurrentEmployeeKey = "current_employee";
    private const string GeminiApiKeyKey = "gemini_api_key";
    private const string GeminiModelKey = "gemini_model";
    private const string GeminiModelUpgradedKey = "gemini_model_upgraded_35";
    private const string UnpaidBreakRulesKey = "unpaid_break_rules_json";
    private const string TelegramEnabledKey = "telegram_reminder_enabled";
    private const string TelegramBotsKey = "telegram_bots_json";
    private const string RelayUrlKey = "reminder_relay_url";
    private const string RelayTokenKey = "reminder_relay_token";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        WriteIndented = false
    };

    public Task<AppSettings> GetAsync()
    {
        // One-time upgrade: the old default (3.1-flash-lite) misreads handwritten rosters;
        // move users still on it to the new default. A model picked by hand stays as is.
        if (!Preferences.Default.Get(GeminiModelUpgradedKey, false))
        {
            if (Preferences.Default.Get(GeminiModelKey, string.Empty).Trim() == GeminiRosterVisionService.FallbackModelId)
                Preferences.Default.Set(GeminiModelKey, GeminiRosterVisionService.DefaultModelId);
            Preferences.Default.Set(GeminiModelUpgradedKey, true);
        }

        var reminderTime = TimeSpan.Parse(Preferences.Default.Get(ReminderTimeKey, "20:00:00"));
        var settings = new AppSettings
        {
            DefaultHourlyWage = (decimal)Preferences.Default.Get(DefaultWageKey, 34.76),
            SaturdayHourlyWage = (decimal)Preferences.Default.Get(SaturdayWageKey, 41.72),
            SundayHourlyWage = (decimal)Preferences.Default.Get(SundayWageKey, 48.67),
            HolidayHourlyWage = (decimal)Preferences.Default.Get(HolidayWageKey, 50.0),
            UnpaidBreakRules = LoadUnpaidBreakRules(),
            DateFormat = Preferences.Default.Get(DateFormatKey, "yyyy-MM-dd"),
            TimeFormat = Preferences.Default.Get(TimeFormatKey, "HH:mm"),
            Language = Preferences.Default.Get(LanguageKey, "zh-CN"),
            FirstDayOfWeek = (DayOfWeek)Math.Clamp(Preferences.Default.Get(FirstDayOfWeekKey, (int)DayOfWeek.Monday), 0, 6),
            ReminderEnabled = Preferences.Default.Get(ReminderEnabledKey, true),
            TelegramReminderEnabled = Preferences.Default.Get(TelegramEnabledKey, false),
            TelegramBots = LoadTelegramBots(),
            RelayUrl = NullIfBlank(Preferences.Default.Get(RelayUrlKey, string.Empty)),
            RelayToken = NullIfBlank(Preferences.Default.Get(RelayTokenKey, string.Empty)),
            ReminderTime = reminderTime,
            ReminderRules = LoadReminderRules(reminderTime),
            HolidayRegionCode = Preferences.Default.Get(HolidayRegionKey, "AU-NT"),
            PublicHolidays = LoadPublicHolidays(),
            CurrentEmployeeName = Preferences.Default.Get(CurrentEmployeeKey, string.Empty),
            GeminiApiKey = Preferences.Default.Get(GeminiApiKeyKey, string.Empty),
            GeminiModel = Preferences.Default.Get(GeminiModelKey, GeminiRosterVisionService.DefaultModelId)
        };

        // Week maths everywhere (home week, calendar, import "this week") reads this static.
        RosterParserService.FirstDayOfWeek = settings.FirstDayOfWeek;

        if (string.IsNullOrWhiteSpace(settings.CurrentEmployeeName))
            settings.CurrentEmployeeName = null;

        if (string.IsNullOrWhiteSpace(settings.GeminiApiKey))
            settings.GeminiApiKey = null;

        if (string.IsNullOrWhiteSpace(settings.GeminiModel))
            settings.GeminiModel = GeminiRosterVisionService.DefaultModelId;

        if (string.IsNullOrWhiteSpace(settings.DateFormat))
            settings.DateFormat = "yyyy-MM-dd";

        if (string.IsNullOrWhiteSpace(settings.TimeFormat))
            settings.TimeFormat = "HH:mm";

        if (settings.Language is not ("zh-CN" or "en"))
            settings.Language = "zh-CN";

        if (string.IsNullOrWhiteSpace(settings.HolidayRegionCode))
            settings.HolidayRegionCode = "AU-NT";

        return Task.FromResult(settings);
    }

    public Task SaveAsync(AppSettings settings)
    {
        Preferences.Default.Set(DefaultWageKey, (double)settings.DefaultHourlyWage);
        Preferences.Default.Set(SaturdayWageKey, (double)settings.SaturdayHourlyWage);
        Preferences.Default.Set(SundayWageKey, (double)settings.SundayHourlyWage);
        Preferences.Default.Set(HolidayWageKey, (double)settings.HolidayHourlyWage);
        Preferences.Default.Set(UnpaidBreakRulesKey, JsonSerializer.Serialize(settings.UnpaidBreakRules ?? [], JsonOptions));
        Preferences.Default.Set(DateFormatKey, settings.DateFormat);
        Preferences.Default.Set(TimeFormatKey, settings.TimeFormat);
        Preferences.Default.Set(LanguageKey, settings.Language);
        Preferences.Default.Set(FirstDayOfWeekKey, (int)settings.FirstDayOfWeek);
        RosterParserService.FirstDayOfWeek = settings.FirstDayOfWeek;
        Preferences.Default.Set(ReminderEnabledKey, settings.ReminderEnabled);
        Preferences.Default.Remove("clock_note_clipboard_enabled");
        Preferences.Default.Set(TelegramEnabledKey, settings.TelegramReminderEnabled);
        Preferences.Default.Set(TelegramBotsKey, JsonSerializer.Serialize(settings.TelegramBots ?? [], JsonOptions));
        Preferences.Default.Set(RelayUrlKey, settings.RelayUrl?.Trim() ?? string.Empty);
        Preferences.Default.Set(RelayTokenKey, settings.RelayToken?.Trim() ?? string.Empty);

        // Drop Reminder Server prefs if present from the temporary experiment.
        Preferences.Default.Remove("reminder_server_enabled");
        Preferences.Default.Remove("reminder_server_base_url");
        Preferences.Default.Remove("reminder_server_api_key");
        Preferences.Default.Remove("reminder_server_channel");
        Preferences.Default.Remove("reminder_server_user_id");
        Preferences.Default.Remove("reminder_server_chat_id");

        if (settings.ReminderRules is { Count: > 0 })
        {
            var firstDayBefore = settings.ReminderRules.FirstOrDefault(r => r.Type == ReminderRuleType.DayBeforeAtTime);
            settings.ReminderTime = firstDayBefore?.TimeOfDay ?? settings.ReminderTime;
        }

        Preferences.Default.Set(ReminderTimeKey, settings.ReminderTime.ToString());
        Preferences.Default.Set(ReminderRulesKey, JsonSerializer.Serialize(settings.ReminderRules ?? [], JsonOptions));
        Preferences.Default.Set(HolidayRegionKey, settings.HolidayRegionCode ?? "AU-NT");
        Preferences.Default.Set(PublicHolidaysKey, JsonSerializer.Serialize(settings.PublicHolidays ?? [], JsonOptions));
        Preferences.Default.Set(CurrentEmployeeKey, settings.CurrentEmployeeName ?? string.Empty);
        Preferences.Default.Set(GeminiApiKeyKey, settings.GeminiApiKey ?? string.Empty);
        Preferences.Default.Set(
            GeminiModelKey,
            string.IsNullOrWhiteSpace(settings.GeminiModel) ? GeminiRosterVisionService.DefaultModelId : settings.GeminiModel.Trim());
        return Task.CompletedTask;
    }

    private static List<UnpaidBreakRule> LoadUnpaidBreakRules()
    {
        var json = Preferences.Default.Get(UnpaidBreakRulesKey, string.Empty);
        if (string.IsNullOrWhiteSpace(json))
            return AppSettings.CreateDefaultUnpaidBreakRules();

        try
        {
            var rules = JsonSerializer.Deserialize<List<UnpaidBreakRule>>(json, JsonOptions);
            return rules is { Count: > 0 }
                ? rules
                : AppSettings.CreateDefaultUnpaidBreakRules();
        }
        catch
        {
            return AppSettings.CreateDefaultUnpaidBreakRules();
        }
    }

    private static List<ReminderRule> LoadReminderRules(TimeSpan legacyTime)
    {
        var json = Preferences.Default.Get(ReminderRulesKey, string.Empty);
        if (!string.IsNullOrWhiteSpace(json))
        {
            try
            {
                var rules = JsonSerializer.Deserialize<List<ReminderRule>>(json, JsonOptions);
                if (rules is { Count: > 0 })
                    return rules;
            }
            catch
            {
                // fall through
            }
        }

        return
        [
            new ReminderRule
            {
                Type = ReminderRuleType.DayBeforeAtTime,
                TimeOfDay = legacyTime
            }
        ];
    }

    private static string? NullIfBlank(string value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static List<TelegramBotConfig> LoadTelegramBots()
    {
        var json = Preferences.Default.Get(TelegramBotsKey, string.Empty);
        if (string.IsNullOrWhiteSpace(json))
            return [];

        try
        {
            return JsonSerializer.Deserialize<List<TelegramBotConfig>>(json, JsonOptions) ?? [];
        }
        catch
        {
            return [];
        }
    }

    private static List<PublicHoliday> LoadPublicHolidays()
    {
        var json = Preferences.Default.Get(PublicHolidaysKey, string.Empty);
        if (string.IsNullOrWhiteSpace(json))
            return [];

        try
        {
            return JsonSerializer.Deserialize<List<PublicHoliday>>(json, JsonOptions) ?? [];
        }
        catch
        {
            return [];
        }
    }
}
