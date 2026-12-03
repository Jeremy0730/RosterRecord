namespace RosterRecord.Models;

public class SalarySummary
{
    public string PeriodLabel { get; set; } = string.Empty;
    public int ShiftCount { get; set; }
    public TimeSpan TotalDuration { get; set; }
    public double TotalHours
    {
        get => TotalDuration.TotalHours;
        set => TotalDuration = WorkDuration.FromHours(value);
    }
    public decimal HourlyWage { get; set; }
    public decimal TotalPay { get; set; }
}
