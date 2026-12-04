namespace RosterRecord.Models;

public class AppSettings
{
    public decimal DefaultHourlyWage { get; set; } = 34.76m;
    public decimal SaturdayHourlyWage { get; set; } = 41.72m;
    public decimal SundayHourlyWage { get; set; } = 48.67m;
    public decimal HolidayHourlyWage { get; set; } = 50m;

    /// <summary>无薪休息规则（按班次工时匹配，命中最高阈值的一条）</summary>
    public List<UnpaidBreakRule> UnpaidBreakRules { get; set; } = CreateDefaultUnpaidBreakRules();

    public static List<UnpaidBreakRule> CreateDefaultUnpaidBreakRules() =>
    [
        new()
        {
            Operator = BreakCompareOperator.GreaterThan,
            AfterHours = 5,
            BreakMinutes = 30
        },
        new()
        {
            Operator = BreakCompareOperator.GreaterThanOrEqual,
            AfterHours = 10,
            BreakMinutes = 60
        }
    ];

    /// <summary>.NET date format, e.g. yyyy-MM-dd</summary>
    public string DateFormat { get; set; } = "yyyy-MM-dd";

    /// <summary>HH:mm (24h) or h:mm tt (12h)</summary>
    public string TimeFormat { get; set; } = "HH:mm";

    /// <summary>zh-CN or en</summary>
    public string Language { get; set; } = "zh-CN";

    /// <summary>First day of the work week (the kitchen's week starts on Friday). Drives home week, calendar grid, "this/next week".</summary>
    public DayOfWeek FirstDayOfWeek { get; set; } = DayOfWeek.Monday;

    public bool ReminderEnabled { get; set; } = true;

    public bool TelegramReminderEnabled { get; set; }

    public List<TelegramBotConfig> TelegramBots { get; set; } = [];

    /// <summary>NAS reminder relay address, e.g. http://192.168.6.8:18082. Empty = not used.</summary>
    public string? RelayUrl { get; set; }

    /// <summary>Must match RELAY_TOKEN in the NAS .env.</summary>
    public string? RelayToken { get; set; }

    /// <summary>Legacy single time; migrated into ReminderRules when loading older installs.</summary>
    public TimeSpan ReminderTime { get; set; } = new(20, 0, 0);

    public List<ReminderRule> ReminderRules { get; set; } =
    [
        new() { Type = ReminderRuleType.DayBeforeAtTime, TimeOfDay = new TimeSpan(20, 0, 0) }
    ];

    /// <summary>Selected holiday region code, e.g. AU-NT</summary>
    public string HolidayRegionCode { get; set; } = "AU-NT";

    public List<PublicHoliday> PublicHolidays { get; set; } = [];

    public string? CurrentEmployeeName { get; set; }
    public string? GeminiApiKey { get; set; }

    /// <summary>Gemini model id for roster vision, e.g. gemini-3.5-flash-lite.</summary>
    public string GeminiModel { get; set; } = "gemini-3.5-flash-lite";
}
