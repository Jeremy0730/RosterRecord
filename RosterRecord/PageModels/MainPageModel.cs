using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RosterRecord.Data;
using RosterRecord.Models;
using RosterRecord.Services;

namespace RosterRecord.PageModels;

public partial class MainPageModel : ObservableObject
{
    private readonly EmployeeRepository _employeeRepository;
    private readonly ShiftRepository _shiftRepository;
    private readonly SettingsRepository _settingsRepository;
    private readonly SalaryCalculatorService _salaryCalculator;
    private readonly ShiftReminderService _reminderService;
    private readonly AppFormatService _formatService;
    private readonly LocalizationService _loc;
    private readonly ModalErrorHandler _errorHandler;

    [ObservableProperty]
    private string _today = string.Empty;

    [ObservableProperty]
    private Employee? _currentEmployee;

    [ObservableProperty]
    private List<Employee> _employees = [];

    [ObservableProperty]
    private string _selectEmployeeLabel = string.Empty;

    private bool _suppressEmployeeChange;

    [ObservableProperty]
    private List<Shift> _upcomingShifts = [];

    [ObservableProperty]
    private SalarySummary? _weekSummary;

    [ObservableProperty]
    private bool _isBusy;

    [ObservableProperty]
    private string _pageTitle = string.Empty;

    [ObservableProperty]
    private string _upcomingTitle = string.Empty;

    [ObservableProperty]
    private string _weekPayTitle = string.Empty;

    [ObservableProperty]
    private string _hoursLabel = string.Empty;

    [ObservableProperty]
    private string _estPayLabel = string.Empty;

    [ObservableProperty]
    private string _importLabel = string.Empty;

    [ObservableProperty]
    private string _scheduleLabel = string.Empty;

    [ObservableProperty]
    private string _salaryLabel = string.Empty;

    [ObservableProperty]
    private string _noEmployeeText = string.Empty;

    [ObservableProperty]
    private string _currentEmployeeLabel = string.Empty;

    [ObservableProperty]
    private string _hoursText = string.Empty;

    [ObservableProperty]
    private string _payText = string.Empty;

    [ObservableProperty]
    private string _editLabel = string.Empty;

    [ObservableProperty]
    private string _deleteLabel = string.Empty;

    [ObservableProperty]
    private string _addShiftLabel = string.Empty;

    public MainPageModel(
        EmployeeRepository employeeRepository,
        ShiftRepository shiftRepository,
        SettingsRepository settingsRepository,
        SalaryCalculatorService salaryCalculator,
        ShiftReminderService reminderService,
        AppFormatService formatService,
        LocalizationService loc,
        ModalErrorHandler errorHandler)
    {
        _employeeRepository = employeeRepository;
        _shiftRepository = shiftRepository;
        _settingsRepository = settingsRepository;
        _salaryCalculator = salaryCalculator;
        _reminderService = reminderService;
        _formatService = formatService;
        _loc = loc;
        _errorHandler = errorHandler;
    }

    [RelayCommand]
    private async Task AppearingAsync()
    {
        try
        {
            IsBusy = true;
            var settings = await _settingsRepository.GetAsync();
            _formatService.Apply(settings);
            _loc.SetLanguage(settings.Language);
            ApplyLabels();

            Today = _formatService.FormatDate(DateTime.Today);

            var employees = await _employeeRepository.ListAsync();
            _suppressEmployeeChange = true;
            Employees = employees;
            CurrentEmployee = employees.FirstOrDefault(e =>
                                  !string.IsNullOrWhiteSpace(settings.CurrentEmployeeName) &&
                                  e.Name.Equals(settings.CurrentEmployeeName, StringComparison.OrdinalIgnoreCase))
                              ?? employees.FirstOrDefault();
            _suppressEmployeeChange = false;

            await LoadEmployeeDataAsync();
            await _reminderService.RescheduleAllAsync();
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

    private void ApplyLabels()
    {
        PageTitle = _loc.T("app_title");
        UpcomingTitle = _loc.T("upcoming");
        WeekPayTitle = _loc.T("week_pay");
        HoursLabel = _loc.T("hours");
        EstPayLabel = _loc.T("est_pay");
        ImportLabel = _loc.T("import_roster");
        ScheduleLabel = _loc.T("view_schedule");
        SalaryLabel = _loc.T("view_salary");
        NoEmployeeText = _loc.T("no_employee");
        CurrentEmployeeLabel = _loc.T("current_employee");
        SelectEmployeeLabel = _loc.T("select_employee");
        EditLabel = _loc.T("shift_edit");
        DeleteLabel = _loc.T("delete");
        AddShiftLabel = _loc.T("shift_add");
    }

    partial void OnCurrentEmployeeChanged(Employee? value)
    {
        if (_suppressEmployeeChange)
            return;

        _ = UpdateCurrentEmployeeAsync(value);
    }

    private async Task LoadEmployeeDataAsync()
    {
        if (CurrentEmployee is null)
        {
            UpcomingShifts = [];
            WeekSummary = null;
            HoursText = string.Empty;
            PayText = string.Empty;
            UpcomingTitle = _loc.T("upcoming");
            WeekPayTitle = _loc.T("week_pay");
            return;
        }

        var now = DateTime.Now;
        var thisWeekStart = RosterParserService.GetWeekStart(now, false);
        var thisWeekShifts = await _shiftRepository.GetByEmployeeWeekAsync(CurrentEmployee.Id, thisWeekStart);

        var nextWeekStart = thisWeekStart.AddDays(7);
        IReadOnlyList<Shift> nextWeekShifts = Array.Empty<Shift>();
        if (HomeWeekResolver.IsPastLastClockOut(thisWeekShifts, now))
            nextWeekShifts = await _shiftRepository.GetByEmployeeWeekAsync(CurrentEmployee.Id, nextWeekStart);

        var weekStart = HomeWeekResolver.ResolveDisplayWeekStart(now, thisWeekShifts, nextWeekShifts.Count > 0);
        var showingNextWeek = weekStart == nextWeekStart;
        var weekShifts = showingNextWeek ? nextWeekShifts : thisWeekShifts;

        UpcomingTitle = showingNextWeek ? _loc.T("upcoming_next") : _loc.T("upcoming");
        WeekPayTitle = showingNextWeek ? _loc.T("week_pay_next") : _loc.T("week_pay");
        UpcomingShifts = _formatService.ApplyDisplay(weekShifts);
        WeekSummary = await _salaryCalculator.GetWeekSummaryAsync(CurrentEmployee.Id, weekStart);
        HoursText = $"{_loc.T("hours")}: {WeekSummary.TotalHours:F1}";
        PayText = $"{_loc.T("est_pay")}: ¥{WeekSummary.TotalPay:F2}";
    }

    private async Task UpdateCurrentEmployeeAsync(Employee? employee)
    {
        try
        {
            IsBusy = true;
            var settings = await _settingsRepository.GetAsync();
            settings.CurrentEmployeeName = employee?.Name;
            await _settingsRepository.SaveAsync(settings);
            await _reminderService.RescheduleAllAsync();
            await LoadEmployeeDataAsync();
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

    [RelayCommand]
    private async Task CopyClockNoteAsync(Shift? shift)
    {
        if (shift is null)
            return;

        try
        {
            var settings = await _settingsRepository.GetAsync();
            var note = ClockNoteFormatter.Format(shift, settings.UnpaidBreakRules);
            await Clipboard.Default.SetTextAsync(note);
            await Shell.Current.DisplayAlertAsync(
                _loc.T("clock_note_title"),
                note,
                _loc.T("ok"));
        }
        catch (Exception ex)
        {
            _errorHandler.HandleError(ex);
        }
    }

    [RelayCommand]
    private async Task EditShiftAsync(Shift? shift)
    {
        if (shift is null || shift.Id <= 0) return;
        await Shell.Current.GoToAsync($"edit-shift?id={shift.Id}");
    }

    [RelayCommand]
    private async Task DeleteShiftAsync(Shift? shift)
    {
        if (shift is null || shift.Id <= 0) return;

        var confirm = await Shell.Current.DisplayAlertAsync(
            _loc.T("shift_delete_title"),
            _loc.T("shift_delete_confirm"),
            _loc.T("delete"),
            _loc.T("cancel"));
        if (!confirm) return;

        try
        {
            IsBusy = true;
            await _shiftRepository.DeleteByIdAsync(shift.Id);
            await _reminderService.RescheduleAllAsync();
            await AppearingAsync();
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

    [RelayCommand]
    private async Task AddShiftAsync()
    {
        if (CurrentEmployee is null)
        {
            await Shell.Current.DisplayAlertAsync(_loc.T("tip"), _loc.T("no_employee"), _loc.T("ok"));
            return;
        }

        await Shell.Current.GoToAsync($"edit-shift?employeeId={CurrentEmployee.Id}");
    }

    [RelayCommand]
    private Task ImportRosterAsync() => Shell.Current.GoToAsync("//import-tab");

    [RelayCommand]
    private Task ViewScheduleAsync() => Shell.Current.GoToAsync("//schedule");

    [RelayCommand]
    private Task ViewSalaryAsync() => Shell.Current.GoToAsync("//salary");
}
