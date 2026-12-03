namespace RosterRecord.Models;

public class ParsedRosterEntry
{
    public string EmployeeName { get; set; } = string.Empty;
    public string Location { get; set; } = string.Empty;
    public DayOfWeek DayOfWeek { get; set; }

    /// <summary>Concrete date read from the roster header (e.g. 04-Dec-26). Null when the roster only has weekdays.</summary>
    public DateTime? Date { get; set; }

    /// <summary>AM / PM block the shift came from, empty when unknown.</summary>
    public string Section { get; set; } = string.Empty;

    /// <summary>True when the end time was not on the roster and a default was filled in.</summary>
    public bool EndTimeEstimated { get; set; }

    public TimeSpan? StartTime { get; set; }
    public TimeSpan? EndTime { get; set; }
    public bool IsOff => !StartTime.HasValue || !EndTime.HasValue;

    public string DisplayText
    {
        get
        {
            if (IsOff)
                return "休息";

            var range = EndTimeEstimated
                ? $"{StartTime:hh\\:mm}-{EndTime:hh\\:mm}?"
                : $"{StartTime:hh\\:mm}-{EndTime:hh\\:mm}";
            var prefix = string.IsNullOrWhiteSpace(Section) ? string.Empty : $"{Section}  ";
            return string.IsNullOrWhiteSpace(Location)
                ? prefix + range
                : $"{prefix}{Location}  {range}";
        }
    }

    public string DayDisplay
    {
        get
        {
            var day = DayOfWeek switch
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
            return Date.HasValue ? $"{Date:MM-dd} {day}" : day;
        }
    }
}
