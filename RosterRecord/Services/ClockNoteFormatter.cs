using RosterRecord.Models;

namespace RosterRecord.Services;

public static class ClockNoteFormatter
{
    public static string Format(Shift shift, IReadOnlyList<UnpaidBreakRule>? breakRules)
    {
        var code = ToLocationCode(shift.Location);
        var range = $"{FormatTime(shift.StartTime)}-{FormatTime(shift.EndTime)}";
        var breakMinutes = UnpaidBreakRule.GetMatchedBreakMinutes(GetGrossHours(shift), breakRules);

        if (string.IsNullOrWhiteSpace(code))
            return breakMinutes > 0
                ? $"{range}, {breakMinutes} minutes break"
                : range;

        return breakMinutes > 0
            ? $"{code}, {range}, {breakMinutes} minutes break"
            : $"{code}, {range}";
    }

    public static string ToLocationCode(string? location)
    {
        var raw = (location ?? string.Empty).Trim();
        if (raw.Length == 0)
            return string.Empty;

        if (raw.Equals("CAS", StringComparison.OrdinalIgnoreCase) ||
            raw.Equals("GTW", StringComparison.OrdinalIgnoreCase) ||
            raw.Equals("AS", StringComparison.OrdinalIgnoreCase))
            return raw.ToUpperInvariant();

        var compact = raw.Replace(" ", string.Empty, StringComparison.Ordinal);
        if (ContainsAny(compact, "casuarina", "casuriana"))
            return "CAS";
        if (ContainsAny(compact, "gateway"))
            return "GTW";
        if (ContainsAny(compact, "alicespring", "alicesprings"))
            return "AS";

        return raw.ToUpperInvariant();
    }

    private static double GetGrossHours(Shift shift)
    {
        var start = shift.Date.Date.Add(shift.StartTime);
        var hours = (shift.GetClockOutDateTime() - start).TotalHours;
        return hours > 0 ? hours : 0;
    }

    private static string FormatTime(TimeSpan time) =>
        DateTime.Today.Add(time).ToString("HH:mm");

    private static bool ContainsAny(string compact, params string[] tokens) =>
        tokens.Any(token => compact.Contains(token, StringComparison.OrdinalIgnoreCase));
}
