using RosterRecord.Models;

namespace RosterRecord.Services;

public static class HomeWeekResolver
{
    /// <summary>
    /// Home page shows this week's roster until the last shift of the week has ended.
    /// After that clock-out, switch to next week when that roster exists.
    /// </summary>
    public static DateTime ResolveDisplayWeekStart(
        DateTime now,
        IReadOnlyList<Shift> thisWeekShifts,
        bool nextWeekHasShifts)
    {
        var thisWeekStart = RosterParserService.GetWeekStart(now, false);
        if (nextWeekHasShifts && IsPastLastClockOut(thisWeekShifts, now))
            return thisWeekStart.AddDays(7);

        return thisWeekStart;
    }

    public static bool IsPastLastClockOut(IReadOnlyList<Shift> weekShifts, DateTime now)
    {
        if (weekShifts is not { Count: > 0 })
            return false;

        var lastClockOut = weekShifts.Max(s => s.GetClockOutDateTime());
        return now > lastClockOut;
    }
}
