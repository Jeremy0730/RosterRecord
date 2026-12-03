using RosterRecord.Models;

namespace RosterRecord.Services;

public static class HomeWeekResolver
{
    /// <summary>
    /// Home shows this week's roster while any shift is still unfinished.
    /// When this week is empty or fully clocked out, switch to next week if that roster exists.
    /// </summary>
    public static DateTime ResolveDisplayWeekStart(
        DateTime now,
        IReadOnlyList<Shift> thisWeekShifts,
        bool nextWeekHasShifts,
        DayOfWeek weekStartDay = WeekConfig.StartDay)
    {
        var thisWeekStart = RosterParserService.GetWeekStart(now, false, weekStartDay);
        if (nextWeekHasShifts && !HasRemainingShifts(thisWeekShifts, now))
            return thisWeekStart.AddDays(7);

        return thisWeekStart;
    }

    public static bool HasRemainingShifts(IReadOnlyList<Shift> weekShifts, DateTime now)
    {
        if (weekShifts is not { Count: > 0 })
            return false;

        return weekShifts.Any(s => !IsFinished(s, now));
    }

    public static bool IsPastLastClockOut(IReadOnlyList<Shift> weekShifts, DateTime now) =>
        !HasRemainingShifts(weekShifts, now);

    public static bool IsFinished(Shift shift, DateTime now)
    {
        var clockOut = shift.GetClockOutDateTime();
        if (clockOut.HasValue)
            return now > clockOut.Value;

        var start = shift.Date.Date.Add(shift.StartTime);
        return now > start.Add(ShiftDefaults.Duration);
    }
}
