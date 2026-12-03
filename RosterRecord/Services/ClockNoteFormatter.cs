using RosterRecord.Models;

namespace RosterRecord.Services;

public static class ClockNoteFormatter
{
    public static string Format(Shift shift, IReadOnlyList<UnpaidBreakRule>? breakRules)
    {
        var code = ToLocationCode(shift.Location);
        var range = shift.EndTime.HasValue
            ? $"{FormatTime(shift.StartTime)}-{FormatTime(shift.EndTime.Value)}"
            : $"{FormatTime(shift.StartTime)} (TBD)";
        var breakMinutes = UnpaidBreakRule.GetMatchedBreakMinutes(WorkDuration.ToHours(shift.Duration), breakRules);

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

    private static string FormatTime(TimeSpan time) =>
        DateTime.Today.Add(time).ToString("HH:mm");

    private static bool ContainsAny(string compact, params string[] tokens) =>
        tokens.Any(token => compact.Contains(token, StringComparison.OrdinalIgnoreCase));
}
