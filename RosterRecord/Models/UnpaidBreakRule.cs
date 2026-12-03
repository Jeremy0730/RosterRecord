namespace RosterRecord.Models;

public enum BreakCompareOperator
{
    /// <summary>工时 &gt; 阈值</summary>
    GreaterThan = 0,

    /// <summary>工时 &gt;= 阈值</summary>
    GreaterThanOrEqual = 1
}

/// <summary>
/// 无薪休息：班次工时满足比较条件时，从计薪工时中扣除休息时长。
/// 多条同时命中时，取阈值最高的那一条（不叠加）。
/// </summary>
public class UnpaidBreakRule
{
    public BreakCompareOperator Operator { get; set; } = BreakCompareOperator.GreaterThan;

    /// <summary>工时阈值（小时）</summary>
    public double AfterHours { get; set; } = 5;

    /// <summary>无薪休息分钟数</summary>
    public int BreakMinutes { get; set; } = 30;

    public bool Matches(double grossHours) =>
        Operator switch
        {
            BreakCompareOperator.GreaterThan => grossHours > AfterHours,
            BreakCompareOperator.GreaterThanOrEqual => grossHours >= AfterHours,
            _ => false
        };

    public static TimeSpan GetPaidDuration(TimeSpan gross, IReadOnlyList<UnpaidBreakRule>? rules)
    {
        var rounded = WorkDuration.RoundToMinutes(gross);
        var breakMinutes = GetMatchedBreakMinutes(WorkDuration.ToHours(rounded), rules);
        if (breakMinutes <= 0)
            return rounded;

        var paid = rounded - TimeSpan.FromMinutes(breakMinutes);
        return paid > TimeSpan.Zero ? paid : TimeSpan.Zero;
    }

    public static double GetPaidHours(double grossHours, IReadOnlyList<UnpaidBreakRule>? rules) =>
        WorkDuration.ToHours(GetPaidDuration(WorkDuration.FromHours(grossHours), rules));

    public static int GetMatchedBreakMinutes(double grossHours, IReadOnlyList<UnpaidBreakRule>? rules)
    {
        if (rules is null || rules.Count == 0 || grossHours <= 0)
            return 0;

        var match = rules
            .Where(r => r.BreakMinutes > 0 && r.Matches(grossHours))
            .OrderByDescending(r => r.AfterHours)
            .ThenByDescending(r => r.BreakMinutes)
            .FirstOrDefault();

        return match?.BreakMinutes ?? 0;
    }
}
