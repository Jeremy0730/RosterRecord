namespace RosterRecord.Models;

public static class ShiftPayCalculator
{
    public static TimeSpan GetPaidDuration(Shift shift, IReadOnlyList<UnpaidBreakRule>? rules)
    {
        if (shift.PaidHours > 0)
            return WorkDuration.FromHours(shift.PaidHours);

        return UnpaidBreakRule.GetPaidDuration(shift.Duration, rules);
    }

    public static double GetPaidHours(Shift shift, IReadOnlyList<UnpaidBreakRule>? rules) =>
        WorkDuration.ToHours(GetPaidDuration(shift, rules));

    public static decimal GetHourlyRate(Shift shift, decimal weekdayWage, Func<DateTime, decimal, decimal> resolveHourlyWage)
    {
        if (shift.HourlyWage > 0)
            return shift.HourlyWage;

        return resolveHourlyWage(shift.Date, weekdayWage);
    }

    public static decimal GetPay(
        Shift shift,
        decimal weekdayWage,
        IReadOnlyList<UnpaidBreakRule>? rules,
        Func<DateTime, decimal, decimal> resolveHourlyWage)
    {
        var hours = GetPaidDuration(shift, rules);
        var rate = GetHourlyRate(shift, weekdayWage, resolveHourlyWage);
        return (decimal)WorkDuration.ToHours(hours) * rate;
    }
}
