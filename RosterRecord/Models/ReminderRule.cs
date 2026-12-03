namespace RosterRecord.Models;

public enum ReminderRuleType
{
    /// <summary>前一天的固定钟点，例如 20:00</summary>
    DayBeforeAtTime = 0,

    /// <summary>开工前 N 分钟，例如 60 = 开工前 1 小时</summary>
    MinutesBeforeStart = 1
}

public class ReminderRule
{
    public ReminderRuleType Type { get; set; } = ReminderRuleType.DayBeforeAtTime;

    /// <summary>仅 DayBeforeAtTime 使用</summary>
    public TimeSpan TimeOfDay { get; set; } = new(20, 0, 0);

    /// <summary>仅 MinutesBeforeStart 使用</summary>
    public int MinutesBefore { get; set; } = 60;

    public DateTime? ResolveNotifyTime(DateTime shiftDate, TimeSpan shiftStart) =>
        Type switch
        {
            ReminderRuleType.DayBeforeAtTime =>
                shiftDate.Date.AddDays(-1).Add(TimeOfDay),
            ReminderRuleType.MinutesBeforeStart =>
                shiftDate.Date.Add(shiftStart).AddMinutes(-Math.Max(1, MinutesBefore)),
            _ => null
        };
}
