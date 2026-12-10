using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RosterRecord.Data;
using RosterRecord.Models;
using RosterRecord.Services;

namespace RosterRecord.PageModels;

public sealed class StatsPeriodOption
{
    public StatsPeriodOption(string key, int weeks = 0, int months = 0, int customDays = 0)
    {
        Key = key;
        Weeks = weeks;
        Months = months;
        CustomDays = customDays;
    }

    public string Key { get; }
    public int Weeks { get; }
    public int Months { get; }
    public int CustomDays { get; set; }
    public string Label { get; set; } = string.Empty;

    public bool IsCustom => Key == "custom";

    public DateTime CalcEnd(DateTime start)
    {
        start = start.Date;
        if (IsCustom && CustomDays > 0)
            return start.AddDays(CustomDays - 1);

        // Inclusive range: day count = (end - start).Days + 1
        if (Months > 0)
            return start.AddMonths(Months).AddDays(-1);

        if (Weeks > 0)
            return start.AddDays(Weeks * 7 - 1);

        return start;
    }
}

public partial class SalaryPageModel : ObservableObject
{
    private readonly EmployeeRepository _employeeRepository;
    private readonly ShiftRepository _shiftRepository;
    private readonly SalaryCalculatorService _salaryCalculator;
    private readonly SettingsRepository _settingsRepository;
    private readonly ShiftReminderService _reminderService;
    private readonly AppFormatService _formatService;
    private readonly LocalizationService _loc;
    private readonly ModalErrorHandler _errorHandler;
    private bool _suppress;
    private bool _updatingEndFromPeriod;

    [ObservableProperty]
    private List<Employee> _employees = [];

    [ObservableProperty]
    private Employee? _selectedEmployee;

    [ObservableProperty]
    private string _focusedEmployeeName = string.Empty;

    [ObservableProperty]
    private bool _isBusy;

    [ObservableProperty]
    private bool _hasEmployee;

    [ObservableProperty]
    private string _pageTitle = string.Empty;

    [ObservableProperty]
    private string _employeePickerTitle = string.Empty;

    [ObservableProperty]
    private string _selectEmployeeLabel = string.Empty;

    [ObservableProperty]
    private string _noEmployeeText = string.Empty;

    [ObservableProperty]
    private string _rangeStartLabel = string.Empty;

    [ObservableProperty]
    private string _rangeEndLabel = string.Empty;

    [ObservableProperty]
    private string _periodLabel = string.Empty;

    [ObservableProperty]
    private string _shiftsSectionTitle = string.Empty;

    [ObservableProperty]
    private string _summaryTitle = string.Empty;

    [ObservableProperty]
    private string _emptyShiftsText = string.Empty;

    [ObservableProperty]
    private DateTime _rangeStart = RosterParserService.GetWeekStart(DateTime.Today, false);

    [ObservableProperty]
    private DateTime _rangeEnd = RosterParserService.GetWeekStart(DateTime.Today, false).AddDays(13);

    [ObservableProperty]
    private List<StatsPeriodOption> _periodOptions = [];

    [ObservableProperty]
    private StatsPeriodOption? _selectedPeriod;

    private bool _rangeInitialized;
    private string? _periodOptionsLanguage;

    [ObservableProperty]
    private string _rangeShiftText = string.Empty;

    [ObservableProperty]
    private string _rangeHoursText = string.Empty;

    [ObservableProperty]
    private bool _hasRangeEstimated;

    [ObservableProperty]
    private string _estimateHint = string.Empty;

    [ObservableProperty]
    private string _rangePayText = string.Empty;

    [ObservableProperty]
    private List<Shift> _rangeShifts = [];

    public SalaryPageModel(
        EmployeeRepository employeeRepository,
        ShiftRepository shiftRepository,
        SalaryCalculatorService salaryCalculator,
        SettingsRepository settingsRepository,
        ShiftReminderService reminderService,
        AppFormatService formatService,
        LocalizationService loc,
        ModalErrorHandler errorHandler)
    {
        _employeeRepository = employeeRepository;
        _shiftRepository = shiftRepository;
        _salaryCalculator = salaryCalculator;
        _settingsRepository = settingsRepository;
        _reminderService = reminderService;
        _formatService = formatService;
        _loc = loc;
        _errorHandler = errorHandler;
        ApplyLabels();
    }

    public Task OnAppearingAsync() => AppearingAsync();

    [RelayCommand]
    private async Task AppearingAsync()
    {
        try
        {
            var settings = await _settingsRepository.GetAsync();
            _formatService.Apply(settings);
            _loc.SetLanguage(settings.Language);
            ApplyLabels();

            _suppress = true;
            Employees = await _employeeRepository.ListAsync();
            SelectedEmployee = Employees.FirstOrDefault(e =>
                                   !string.IsNullOrWhiteSpace(settings.CurrentEmployeeName) &&
                                   e.Name.Equals(settings.CurrentEmployeeName, StringComparison.OrdinalIgnoreCase))
                               ?? Employees.FirstOrDefault();
            FocusedEmployeeName = SelectedEmployee?.Name ?? string.Empty;
            HasEmployee = SelectedEmployee is not null;

            // First visit: this week (per the configured week start) + 2-week interval.
            if (!_rangeInitialized)
            {
                _rangeInitialized = true;
                RangeStart = RosterParserService.GetWeekStart(DateTime.Today, false);
                SelectedPeriod = PeriodOptions.FirstOrDefault(o => o.Key == "2w");
            }
            else if (SelectedPeriod is null && PeriodOptions.Count > 0)
            {
                SelectedPeriod = PeriodOptions.FirstOrDefault(o => o.Key == "2w") ?? PeriodOptions[0];
            }

            ApplyPeriodToEnd();
            _suppress = false;

            if (!HasEmployee)
            {
                ClearAll();
                return;
            }

            await RefreshAsync();
        }
        catch (Exception ex)
        {
            _errorHandler.HandleError(ex);
        }
        finally
        {
            _suppress = false;
        }
    }

    private void ApplyLabels()
    {
        PageTitle = _loc.T("nav_stats");
        EstimateHint = _loc.T("estimate_hint");
        EmployeePickerTitle = _loc.T("current_employee");
        SelectEmployeeLabel = _loc.T("select_employee");
        NoEmployeeText = _loc.T("no_employee");
        RangeStartLabel = _loc.T("stats_range_start");
        RangeEndLabel = _loc.T("stats_range_end");
        PeriodLabel = _loc.T("stats_period");
        ShiftsSectionTitle = _loc.T("shifts");
        SummaryTitle = _loc.T("stats_range");
        EmptyShiftsText = _loc.T("schedule_empty");

        // Rebuilding the list resets the Picker selection, so only rebuild when the language changes.
        if (_periodOptionsLanguage == _loc.Language && PeriodOptions.Count > 0)
            return;
        _periodOptionsLanguage = _loc.Language;

        PeriodOptions =
        [
            new StatsPeriodOption("1w", weeks: 1) { Label = _loc.T("stats_period_1w") },
            new StatsPeriodOption("2w", weeks: 2) { Label = _loc.T("stats_period_2w") },
            new StatsPeriodOption("4w", weeks: 4) { Label = _loc.T("stats_period_4w") },
            new StatsPeriodOption("1m", months: 1) { Label = _loc.T("stats_period_1m") },
            new StatsPeriodOption("3m", months: 3) { Label = _loc.T("stats_period_3m") },
        ];

        var previousKey = SelectedPeriod?.Key;
        SelectedPeriod = PeriodOptions.FirstOrDefault(o => o.Key == previousKey)
                         ?? PeriodOptions.FirstOrDefault(o => o.Key == "2w")
                         ?? PeriodOptions.FirstOrDefault();
    }

    private void ClearAll()
    {
        RangeShifts = [];
        RangeShiftText = RangeHoursText = RangePayText = string.Empty;
        HasRangeEstimated = false;
    }

    private void ApplyPeriodToEnd()
    {
        if (SelectedPeriod is null || SelectedPeriod.IsCustom)
            return;

        var end = SelectedPeriod.CalcEnd(RangeStart.Date);
        if (RangeEnd.Date == end)
            return;

        _updatingEndFromPeriod = true;
        RangeEnd = end;
        _updatingEndFromPeriod = false;
    }

    private void ApplyCustomPeriodFromDates()
    {
        // A date matching a preset (e.g. the picker echoing back start + 13 days) keeps that preset.
        var preset = PeriodOptions.FirstOrDefault(o => !o.IsCustom && o.CalcEnd(RangeStart.Date) == RangeEnd.Date);
        if (preset is not null)
        {
            SelectedPeriod = preset;
            return;
        }

        var spanDays = RangeEnd.Date >= RangeStart.Date
            ? (RangeEnd.Date - RangeStart.Date).Days + 1
            : (RangeStart.Date - RangeEnd.Date).Days + 1;
        SetCustomPeriod(Math.Max(1, spanDays), select: true);
    }

    private void SetCustomPeriod(int days, bool select)
    {
        days = Math.Max(1, days);
        var presets = PeriodOptions.Where(o => !o.IsCustom).ToList();
        var custom = new StatsPeriodOption("custom", customDays: days)
        {
            Label = string.Format(_loc.T("stats_period_custom"), days)
        };

        PeriodOptions = [..presets, custom];
        if (select)
            SelectedPeriod = custom;
    }

    partial void OnSelectedEmployeeChanged(Employee? value)
    {
        HasEmployee = value is not null;
        FocusedEmployeeName = value?.Name ?? string.Empty;
        if (_suppress) return;
        _ = UpdateCurrentEmployeeAsync(value);
    }

    private async Task UpdateCurrentEmployeeAsync(Employee? employee)
    {
        try
        {
            var settings = await _settingsRepository.GetAsync();
            settings.CurrentEmployeeName = employee?.Name;
            await _settingsRepository.SaveAsync(settings);
            await _reminderService.RescheduleAllAsync();
            await RefreshAsync();
        }
        catch (Exception ex)
        {
            _errorHandler.HandleError(ex);
        }
    }

    partial void OnRangeStartChanged(DateTime value)
    {
        if (_suppress) return;

        _suppress = true;
        if (SelectedPeriod?.IsCustom == true)
        {
            _updatingEndFromPeriod = true;
            RangeEnd = SelectedPeriod.CalcEnd(value.Date);
            _updatingEndFromPeriod = false;
        }
        else
        {
            ApplyPeriodToEnd();
        }

        _suppress = false;
        _ = RefreshAsync();
    }

    partial void OnSelectedPeriodChanged(StatsPeriodOption? value)
    {
        if (_suppress || value is null) return;

        _suppress = true;
        if (!value.IsCustom)
            ApplyPeriodToEnd();

        _suppress = false;
        _ = RefreshAsync();
    }

    partial void OnRangeEndChanged(DateTime value)
    {
        if (_suppress || _updatingEndFromPeriod)
            return;

        _suppress = true;
        ApplyCustomPeriodFromDates();
        _suppress = false;
        _ = RefreshAsync();
    }

    [RelayCommand]
    private async Task RefreshAsync()
    {
        if (SelectedEmployee is null)
        {
            ClearAll();
            return;
        }

        try
        {
            IsBusy = true;
            var from = RangeStart.Date;
            var to = RangeEnd.Date;
            if (to < from)
                (from, to) = (to, from);

            var summary = await _salaryCalculator.GetRangeSummaryAsync(SelectedEmployee.Id, from, to);
            RangeShiftText = $"{_loc.T("shifts")}: {summary.ShiftCount}";
            RangeHoursText = $"{_loc.T("hours")}: {AppFormatService.FormatDuration(summary.TotalHours)}";
            HasRangeEstimated = summary.HasEstimated;
            RangePayText = $"{_loc.T("pay")}: ¥{summary.TotalPay:F2}";

            var shifts = await _shiftRepository.GetByEmployeeRangeAsync(SelectedEmployee.Id, from, to);
            RangeShifts = _formatService.ApplyDisplay(shifts);
        }
        catch (Exception ex)
        {
            _errorHandler.HandleError(ex);
        }
        finally
        {
            IsBusy = false;
        }
    }
}
