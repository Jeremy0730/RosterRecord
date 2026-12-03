namespace RosterRecord.Models;

public class ParsedRosterEntry
{
    public string EmployeeName { get; set; } = string.Empty;
    public string Location { get; set; } = string.Empty;
    public DayOfWeek DayOfWeek { get; set; }
    public TimeSpan? StartTime { get; set; }
    public TimeSpan? EndTime { get; set; }
    public int WeekNumber { get; set; } = 1;
    public string ShiftType { get; set; } = string.Empty; // "AM", "PM", or empty
    public DateTime? SpecificDate { get; set; }
    public bool IsEndEstimated { get; set; } = true;
    public bool IsClockAdjusted { get; set; }
    public bool IsPunchCreated { get; set; }
    public bool IsOff => !StartTime.HasValue;

    public string ShiftTypeDisplay => ShiftType.ToUpperInvariant() switch
    {
        "AM" => "中午 (AM)",
        "PM" => "晚上 (PM)",
        _ => string.Empty
    };

    public string ShiftTypeBadge => ShiftType.ToUpperInvariant() switch
    {
        "AM" => "[AM 中午]",
        "PM" => "[PM 晚上]",
        _ => string.Empty
    };

    public string DisplayText
    {
        get
        {
            if (IsOff)
                return "休息";

            var timeStr = EndTime.HasValue
                ? $"{StartTime:hh\\:mm} - {EndTime:hh\\:mm}"
                : $"{StartTime:hh\\:mm} (待更新)";

            if (IsPunchCreated)
                timeStr += " (临时加时)";
            else if (IsClockAdjusted)
                timeStr += " (已打卡)";
            else if (IsEndEstimated && EndTime.HasValue)
                timeStr += " (默认4小时)";

            var typePrefix = !string.IsNullOrWhiteSpace(ShiftTypeBadge) ? $"{ShiftTypeBadge} " : string.Empty;
            var locPrefix = !string.IsNullOrWhiteSpace(Location) ? $"{Location}  " : string.Empty;

            return $"{typePrefix}{locPrefix}{timeStr}";
        }
    }

    public string DayDisplay
    {
        get
        {
            var dayName = DayOfWeek switch
            {
                DayOfWeek.Monday => "周一",
                DayOfWeek.Tuesday => "周二",
                DayOfWeek.Wednesday => "周三",
                DayOfWeek.Thursday => "周四",
                DayOfWeek.Friday => "周五",
                DayOfWeek.Saturday => "周六",
                DayOfWeek.Sunday => "周日",
                _ => DayOfWeek.ToString()
            };

            var weekPrefix = WeekNumber > 1 ? $"第{WeekNumber}周 " : string.Empty;
            if (SpecificDate.HasValue)
                return $"{weekPrefix}{dayName} ({SpecificDate.Value:MM/dd})";

            return $"{weekPrefix}{dayName}";
        }
    }
}
