namespace RosterRecord.Models;

public class Shift
{
    public int Id { get; set; }
    public int EmployeeId { get; set; }
    public string EmployeeName { get; set; } = string.Empty;
    public string Location { get; set; } = string.Empty;
    public DateTime Date { get; set; }
    public TimeSpan StartTime { get; set; }
    public TimeSpan EndTime { get; set; }
    public DateTime WeekStart { get; set; }

    /// <summary>Imported or overridden hourly rate; 0 = use app wage rules.</summary>
    public decimal HourlyWage { get; set; }

    /// <summary>Imported paid hours; 0 = derive from shift duration and break rules.</summary>
    public double PaidHours { get; set; }

    /// <summary>
    /// True once start/end were corrected from the punch card (or confirmed by the user).
    /// Roster times are only an estimate until then.
    /// </summary>
    public bool IsVerified { get; set; }

    public bool IsEstimated => !IsVerified;

    public double Hours => (GetClockOutDateTime() - Date.Date.Add(StartTime)).TotalHours;

    /// <summary>Filled by viewmodels using AppFormatService.</summary>
    public string TimeRange { get; set; } = string.Empty;

    /// <summary>Unpaid break text, e.g. 休息 30 分钟. Empty when none.</summary>
    public string BreakDisplay { get; set; } = string.Empty;

    public bool HasBreak => !string.IsNullOrWhiteSpace(BreakDisplay);

    /// <summary>Filled by viewmodels using AppFormatService — weekday + date.</summary>
    public string DayLabel { get; set; } = string.Empty;

    /// <summary>Weekday only, e.g. 周三 / Wed.</summary>
    public string WeekdayLabel { get; set; } = string.Empty;

    /// <summary>True when the shift date is before today (for list styling).</summary>
    public bool IsPast { get; set; }

    public Color CardBackgroundColor { get; set; } = Colors.Transparent;

    public Color PrimaryTextColor { get; set; } = Colors.Black;

    public string LocationDisplay => string.IsNullOrWhiteSpace(Location) ? string.Empty : Location;

    public string DetailDisplay => string.IsNullOrWhiteSpace(Location)
        ? TimeRange
        : $"{Location}  {TimeRange}";

    /// <summary>
    /// Clock-out instant. Overnight shifts (end earlier than start) roll into the next calendar day.
    /// </summary>
    public DateTime GetClockOutDateTime()
    {
        var end = Date.Date.Add(EndTime);
        if (EndTime < StartTime)
            end = end.AddDays(1);
        return end;
    }
}
