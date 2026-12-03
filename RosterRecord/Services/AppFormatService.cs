using System.Globalization;
using RosterRecord.Models;

namespace RosterRecord.Services;

/// <summary>
/// Cached display settings for date/time formatting across the app.
/// </summary>
public class AppFormatService
{
    private AppSettings _settings = new();

    public AppSettings Current => _settings;

    public void Apply(AppSettings settings)
    {
        _settings = settings;
        var culture = settings.Language.StartsWith("zh", StringComparison.OrdinalIgnoreCase)
            ? new CultureInfo("zh-CN")
            : new CultureInfo("en-US");

        CultureInfo.DefaultThreadCurrentCulture = culture;
        CultureInfo.DefaultThreadCurrentUICulture = culture;
        CultureInfo.CurrentCulture = culture;
        CultureInfo.CurrentUICulture = culture;
    }

    public string FormatDate(DateTime date)
    {
        try
        {
            return date.ToString(_settings.DateFormat, CultureInfo.CurrentCulture);
        }
        catch
        {
            return date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        }
    }

    public string FormatTime(TimeSpan time)
    {
        var dt = DateTime.Today.Add(time);
        try
        {
            return dt.ToString(_settings.TimeFormat, CultureInfo.CurrentCulture);
        }
        catch
        {
            return dt.ToString("HH:mm", CultureInfo.InvariantCulture);
        }
    }

    public string FormatTimeRange(TimeSpan start, TimeSpan end) =>
        $"{FormatTime(start)} - {FormatTime(end)}";

    public string FormatWorkedHours(TimeSpan duration) => WorkDuration.Format(duration);

    public string FormatWorkedHours(double hours) => WorkDuration.FormatHours(hours);

    public string FormatWeekday(DateTime date)
    {
        var culture = _settings.Language.StartsWith("zh", StringComparison.OrdinalIgnoreCase)
            ? new CultureInfo("zh-CN")
            : new CultureInfo("en-US");
        return date.ToString("ddd", culture);
    }

    public void ApplyDisplay(Shift shift)
    {
        shift.WeekdayLabel = FormatWeekday(shift.Date);
        shift.DayLabel = $"{shift.WeekdayLabel} · {FormatDate(shift.Date)}";
        var zh = _settings.Language.StartsWith("zh", StringComparison.OrdinalIgnoreCase);
        if (shift.EndTime.HasValue)
        {
            var range = FormatTimeRange(shift.StartTime, shift.EndTime.Value);
            shift.PlainTimeRange = range;
            shift.TimeRange = shift.IsEndEstimated
                ? (zh ? $"{range} · 估" : $"{range} · est.")
                : range;
        }
        else
        {
            shift.TimeRange = zh
                ? $"{FormatTime(shift.StartTime)} (待更新)"
                : $"{FormatTime(shift.StartTime)} (TBD)";
            shift.PlainTimeRange = shift.TimeRange;
        }

        var paid = ShiftPayCalculator.GetPaidDuration(shift, _settings.UnpaidBreakRules);
        shift.HoursDisplay = paid > TimeSpan.Zero
            ? (zh ? $"工时 {FormatWorkedHours(paid)}" : $"{FormatWorkedHours(paid)} hrs")
            : string.Empty;
        shift.IsPast = shift.Date.Date < DateTime.Today;

        var breakMinutes = UnpaidBreakRule.GetMatchedBreakMinutes(shift.Hours, _settings.UnpaidBreakRules);
        if (breakMinutes > 0)
        {
            shift.BreakDisplay = zh
                ? $"休息 {breakMinutes} 分钟"
                : $"Break {breakMinutes} min";
        }
        else
        {
            shift.BreakDisplay = string.Empty;
        }

        var dark = Application.Current?.RequestedTheme == AppTheme.Dark;
        if (shift.IsPast)
        {
            shift.CardBackgroundColor = dark ? Color.FromArgb("#2A2A2A") : Color.FromArgb("#F0F0F0");
            shift.PrimaryTextColor = dark ? Color.FromArgb("#9E9E9E") : Color.FromArgb("#6E6E6E");
        }
        else
        {
            shift.CardBackgroundColor = dark ? Color.FromArgb("#1E2A3A") : Color.FromArgb("#E8F1FF");
            shift.PrimaryTextColor = dark ? Color.FromArgb("#8CB4E8") : Color.FromArgb("#1A4B8C");
        }
    }

    public List<Shift> ApplyDisplay(IEnumerable<Shift> shifts)
    {
        var list = shifts.ToList();
        foreach (var shift in list)
            ApplyDisplay(shift);
        return list;
    }

    public decimal ResolveHourlyWage(DateTime date, decimal weekdayWage)
    {
        if (IsPublicHoliday(date))
            return _settings.HolidayHourlyWage;

        return date.DayOfWeek switch
        {
            DayOfWeek.Saturday => _settings.SaturdayHourlyWage,
            DayOfWeek.Sunday => _settings.SundayHourlyWage,
            _ => weekdayWage
        };
    }

    public bool IsPublicHoliday(DateTime date)
    {
        var d = date.Date;
        if (_settings.PublicHolidays is { Count: > 0 })
            return _settings.PublicHolidays.Any(h => h.Date.Date == d);

        // Fallback before user imports holidays.
        return HolidayCalendar.IsHoliday(d);
    }

    public string? GetHolidayName(DateTime date)
    {
        var d = date.Date;
        return _settings.PublicHolidays?
            .FirstOrDefault(h => h.Date.Date == d)?.Name;
    }
}
