using System.Globalization;
using System.Text.RegularExpressions;

namespace RosterRecord.Models;

/// <summary>
/// Worked time as hours:minutes, matching punch-card totals such as 4:02 or 5:30.
/// </summary>
public static class WorkDuration
{
    private static readonly Regex Hm = new(
        @"^\s*(?<h>\d{1,4})[:：](?<m>\d{1,2})\s*$",
        RegexOptions.Compiled);

    public static TimeSpan RoundToMinutes(TimeSpan duration)
    {
        if (duration <= TimeSpan.Zero)
            return TimeSpan.Zero;

        var minutes = (int)Math.Round(duration.TotalMinutes, MidpointRounding.AwayFromZero);
        return TimeSpan.FromMinutes(Math.Max(0, minutes));
    }

    public static TimeSpan FromHours(double hours)
    {
        if (double.IsNaN(hours) || hours <= 0)
            return TimeSpan.Zero;

        var minutes = (int)Math.Round(hours * 60.0, MidpointRounding.AwayFromZero);
        return TimeSpan.FromMinutes(Math.Max(0, minutes));
    }

    public static double ToHours(TimeSpan duration) =>
        RoundToMinutes(duration).TotalHours;

    public static string Format(TimeSpan duration)
    {
        var rounded = RoundToMinutes(duration);
        var totalMinutes = (int)Math.Round(rounded.TotalMinutes, MidpointRounding.AwayFromZero);
        totalMinutes = Math.Max(0, totalMinutes);
        var hours = totalMinutes / 60;
        var minutes = totalMinutes % 60;
        return $"{hours}:{minutes:00}";
    }

    public static string FormatHours(double hours) => Format(FromHours(hours));

    public static bool TryParse(string? raw, out TimeSpan duration)
    {
        duration = TimeSpan.Zero;
        if (string.IsNullOrWhiteSpace(raw))
            return false;

        var text = raw.Trim();
        var match = Hm.Match(text);
        if (match.Success)
        {
            var hours = int.Parse(match.Groups["h"].Value, CultureInfo.InvariantCulture);
            var minutes = int.Parse(match.Groups["m"].Value, CultureInfo.InvariantCulture);
            if (minutes is < 0 or >= 60)
                return false;

            duration = TimeSpan.FromHours(hours) + TimeSpan.FromMinutes(minutes);
            return true;
        }

        if (double.TryParse(text, NumberStyles.Float, CultureInfo.CurrentCulture, out var hoursValue) ||
            double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out hoursValue))
        {
            if (hoursValue < 0)
                return false;

            duration = FromHours(hoursValue);
            return true;
        }

        return false;
    }
}
