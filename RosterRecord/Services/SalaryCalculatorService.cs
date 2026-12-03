using RosterRecord.Data;
using RosterRecord.Models;

namespace RosterRecord.Services;

public class SalaryCalculatorService
{
    private readonly ShiftRepository _shiftRepository;
    private readonly EmployeeRepository _employeeRepository;
    private readonly AppFormatService _formatService;
    private readonly LocalizationService _loc;

    public SalaryCalculatorService(
        ShiftRepository shiftRepository,
        EmployeeRepository employeeRepository,
        AppFormatService formatService,
        LocalizationService loc)
    {
        _shiftRepository = shiftRepository;
        _employeeRepository = employeeRepository;
        _formatService = formatService;
        _loc = loc;
    }

    public async Task<SalarySummary> GetWeekSummaryAsync(int employeeId, DateTime weekStart)
    {
        var employee = (await _employeeRepository.ListAsync()).FirstOrDefault(e => e.Id == employeeId);
        var from = weekStart.Date;
        var to = from.AddDays(6);
        var shifts = await _shiftRepository.GetByEmployeeRangeAsync(employeeId, from, to);
        var weekdayWage = employee?.HourlyWage ?? _formatService.Current.DefaultHourlyWage;

        return BuildSummary(
            string.Format(_loc.T("week_of"), _formatService.FormatDate(weekStart.Date)),
            shifts,
            weekdayWage);
    }

    public async Task<SalarySummary> GetMonthSummaryAsync(int employeeId, int year, int month)
    {
        var employee = (await _employeeRepository.ListAsync()).FirstOrDefault(e => e.Id == employeeId);
        var start = new DateTime(year, month, 1);
        var end = start.AddMonths(1).AddDays(-1);
        var shifts = await _shiftRepository.GetByEmployeeRangeAsync(employeeId, start, end);
        var weekdayWage = employee?.HourlyWage ?? _formatService.Current.DefaultHourlyWage;

        return BuildSummary(
            string.Format(_loc.T("month_of"), year, month),
            shifts,
            weekdayWage);
    }

    public async Task<SalarySummary> GetRangeSummaryAsync(int employeeId, DateTime start, DateTime end)
    {
        var employee = (await _employeeRepository.ListAsync()).FirstOrDefault(e => e.Id == employeeId);
        var from = start.Date;
        var to = end.Date;
        if (to < from)
            (from, to) = (to, from);

        var shifts = await _shiftRepository.GetByEmployeeRangeAsync(employeeId, from, to);
        var weekdayWage = employee?.HourlyWage ?? _formatService.Current.DefaultHourlyWage;

        return BuildSummary(
            $"{_formatService.FormatDate(from)} ~ {_formatService.FormatDate(to)}",
            shifts,
            weekdayWage);
    }

    public async Task<decimal> GetDayPayAsync(int employeeId, DateTime date)
    {
        var employee = (await _employeeRepository.ListAsync()).FirstOrDefault(e => e.Id == employeeId);
        var weekdayWage = employee?.HourlyWage ?? _formatService.Current.DefaultHourlyWage;
        var shifts = await _shiftRepository.GetByEmployeeRangeAsync(employeeId, date.Date, date.Date);
        var rules = _formatService.Current.UnpaidBreakRules;
        return shifts.Sum(s => ShiftPayCalculator.GetPay(
            s,
            weekdayWage,
            rules,
            _formatService.ResolveHourlyWage));
    }

    private SalarySummary BuildSummary(string periodLabel, List<Shift> shifts, decimal weekdayWage)
    {
        decimal totalPay = 0;
        var totalDuration = TimeSpan.Zero;
        var rules = _formatService.Current.UnpaidBreakRules;

        foreach (var shift in shifts)
        {
            var paid = ShiftPayCalculator.GetPaidDuration(shift, rules);
            totalDuration += paid;
            totalPay += ShiftPayCalculator.GetPay(shift, weekdayWage, rules, _formatService.ResolveHourlyWage);
        }

        return new SalarySummary
        {
            PeriodLabel = periodLabel,
            ShiftCount = shifts.Count,
            TotalDuration = totalDuration,
            HourlyWage = weekdayWage,
            TotalPay = totalPay
        };
    }
}
