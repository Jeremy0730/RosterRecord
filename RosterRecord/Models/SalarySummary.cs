namespace RosterRecord.Models;

public class SalarySummary
{
    public string PeriodLabel { get; set; } = string.Empty;
    public int ShiftCount { get; set; }
    /// <summary>Shifts whose times are still roster estimates (not corrected by a punch card).</summary>
    public int EstimatedCount { get; set; }
    public bool HasEstimated => EstimatedCount > 0;
    public double TotalHours { get; set; }
    public decimal HourlyWage { get; set; }
    public decimal TotalPay { get; set; }
}
