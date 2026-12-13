namespace RosterRecord.Models;

public class Shift
{
    public int Id { get; set; }
    public int EmployeeId { get; set; }
    public string EmployeeName { get; set; } = string.Empty;
    public string Location { get; set; } = string.Empty;
    public DateTime Date { get; set; }
    public TimeSpan StartTime { get; set; }
    public TimeSpan? EndTime { get; set; }
    public DateTime WeekStart { get; set; }

    /// <summary>estimated (default 4h), rostered (printed on the roster), or manual (edited).</summary>
    public string EndTimeSource { get; set; } = ShiftEndTimeSource.Estimated;

    public bool IsEndEstimated => EndTimeSource == ShiftEndTimeSource.Estimated;

    /// <summary>Imported or overridden hourly rate; 0 = use app wage rules.</summary>
    public decimal HourlyWage { get; set; }

    /// <summary>Imported paid hours; 0 = derive from shift duration and break rules.</summary>
    public double PaidHours { get; set; }

    public TimeSpan Duration
    {
        get
        {
            var clockOut = GetClockOutDateTime();
            if (!clockOut.HasValue)
                return TimeSpan.Zero;

            var duration = clockOut.Value - Date.Date.Add(StartTime);
            return duration > TimeSpan.Zero ? WorkDuration.RoundToMinutes(duration) : TimeSpan.Zero;
        }
    }

    public double Hours => Duration.TotalHours;

    /// <summary>Filled by viewmodels using AppFormatService — e.g. 5:30.</summary>
    public string HoursDisplay { get; set; } = string.Empty;

    public bool HasHoursDisplay => !string.IsNullOrWhiteSpace(HoursDisplay);

    /// <summary>Filled by viewmodels using AppFormatService.</summary>
    public string TimeRange { get; set; } = string.Empty;

    /// <summary>Unpaid break text, e.g. 休息 30 分钟. Empty when none.</summary>
    public string BreakDisplay { get; set; } = string.Empty;

    public bool HasBreak => !string.IsNullOrWhiteSpace(BreakDisplay);

    /// <summary>Filled by viewmodels using AppFormatService — weekday + date.</summary>
    public string DayLabel { get; set; } = string.Empty;

    /// <summary>Weekday only, e.g. 周三 / Wed.</summary>
    public string WeekdayLabel { get; set; } = string.Empty;

    /// <summary>True from 30 min after clock-out (see <see cref="GetPastAt"/>), for list styling.</summary>
    public bool IsPast { get; set; }

    public Color CardBackgroundColor { get; set; } = Colors.Transparent;

    public Color PrimaryTextColor { get; set; } = Colors.Black;

    public string LocationDisplay => string.IsNullOrWhiteSpace(Location) ? string.Empty : Location;

    public string DetailDisplay => string.IsNullOrWhiteSpace(Location)
        ? TimeRange
        : $"{Location}  {TimeRange}";

    /// <summary>
    /// Clock-out instant. Overnight shifts (end earlier than start) roll into the next calendar day.
    /// Returns null if EndTime is not set.
    /// </summary>
    public DateTime? GetClockOutDateTime()
    {
        if (!EndTime.HasValue)
            return null;

        var end = Date.Date.Add(EndTime.Value);
        if (EndTime.Value < StartTime)
            end = end.AddDays(1);
        return end;
    }

    /// <summary>Clock-out instant, or start + default duration when no end time is set.</summary>
    public DateTime GetEndDateTime() =>
        GetClockOutDateTime() ?? Date.Date.Add(StartTime).Add(ShiftDefaults.Duration);

    /// <summary>When the shift starts counting as over: clock-out + <see cref="ShiftDefaults.PastGrace"/>.</summary>
    public DateTime GetPastAt() => GetEndDateTime().Add(ShiftDefaults.PastGrace);
}
