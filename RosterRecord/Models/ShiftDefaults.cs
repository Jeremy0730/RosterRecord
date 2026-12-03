namespace RosterRecord.Models;

public static class ShiftDefaults
{
    public const double DurationHours = 4;

    public static readonly TimeSpan Duration = TimeSpan.FromHours(DurationHours);

    /// <summary>Roster start and punch clock-in match if they are within this many minutes.</summary>
    public const int ClockInMatchMinutes = 30;

    public static readonly TimeSpan TypicalAmStart = new(10, 0, 0);

    public static readonly TimeSpan TypicalPmStart = new(17, 0, 0);
}

public static class ShiftEndTimeSource
{
    public const string Estimated = "estimated";
    public const string Clock = "clock";
    public const string Manual = "manual";
}
