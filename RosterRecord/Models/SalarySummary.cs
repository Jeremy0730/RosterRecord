namespace RosterRecord.Models;

public class SalarySummary
{
    public string PeriodLabel { get; set; } = string.Empty;
    public int ShiftCount { get; set; }
    public double TotalHours { get; set; }
    public decimal HourlyWage { get; set; }
    public decimal TotalPay { get; set; }
}
