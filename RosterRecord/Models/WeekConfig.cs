namespace RosterRecord.Models;

public static class WeekConfig
{
    /// <summary>
    /// First day of a roster week. Sales rosters run Monday→Sunday.
    /// Single source of truth for week alignment across import, calendar, salary and reminders.
    /// </summary>
    public const DayOfWeek StartDay = DayOfWeek.Monday;
}
