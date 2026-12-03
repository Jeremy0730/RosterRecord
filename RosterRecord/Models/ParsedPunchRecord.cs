namespace RosterRecord.Models;

public class ParsedPunchRecord
{
    public string EmployeeName { get; set; } = string.Empty;
    public DateTime Date { get; set; }
    public DayOfWeek? Weekday { get; set; }
    public int? MonthNumber { get; set; }
    public DateTime? PeriodStart { get; set; }
    public DateTime? PeriodEnd { get; set; }
    public TimeSpan? ClockIn { get; set; }
    public TimeSpan? ClockOut { get; set; }
    public string ShiftType { get; set; } = string.Empty;
    public bool IsMatched { get; set; }

    public bool HasDate => Date.Year >= 2000;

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
            var typePrefix = string.IsNullOrWhiteSpace(ShiftTypeBadge) ? string.Empty : $"{ShiftTypeBadge} ";
            var name = string.IsNullOrWhiteSpace(EmployeeName) ? string.Empty : $"{EmployeeName}  ";
            var inStr = ClockIn.HasValue ? $"{ClockIn:hh\\:mm}" : "--:--";
            var outStr = ClockOut.HasValue ? $"{ClockOut:hh\\:mm}" : "--:--";
            var match = IsMatched ? "已匹配" : "未匹配";
            var day = HasDate
                ? Date.ToString("MM/dd")
                : Weekday switch
                {
                    DayOfWeek.Monday => "周一",
                    DayOfWeek.Tuesday => "周二",
                    DayOfWeek.Wednesday => "周三",
                    DayOfWeek.Thursday => "周四",
                    DayOfWeek.Friday => "周五",
                    DayOfWeek.Saturday => "周六",
                    DayOfWeek.Sunday => "周日",
                    _ => MonthNumber.HasValue ? $"{MonthNumber}月" : "日期未知"
                };
            return $"{typePrefix}{name}{day}  {inStr} → {outStr}  ({match})";
        }
    }
}
