using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RosterRecord.Data;
using RosterRecord.Models;
using RosterRecord.Services;

namespace RosterRecord.PageModels;

public partial class EditShiftPageModel : ObservableObject, IQueryAttributable
{
    private readonly ShiftRepository _shiftRepository;
    private readonly EmployeeRepository _employeeRepository;
    private readonly SettingsRepository _settingsRepository;
    private readonly ShiftReminderService _reminderService;
    private readonly AppFormatService _formatService;
    private readonly LocalizationService _loc;
    private readonly ModalErrorHandler _errorHandler;

    private int _shiftId;
    private int _employeeId;

    [ObservableProperty]
    private string _pageTitle = string.Empty;

    [ObservableProperty]
    private string _dateLabel = string.Empty;

    [ObservableProperty]
    private string _startLabel = string.Empty;

    [ObservableProperty]
    private string _endLabel = string.Empty;

    [ObservableProperty]
    private string _locationLabel = string.Empty;

    [ObservableProperty]
    private string _saveLabel = string.Empty;

    [ObservableProperty]
    private string _cancelLabel = string.Empty;

    [ObservableProperty]
    private DateTime _date = DateTime.Today;

    [ObservableProperty]
    private TimeSpan _startTime = new(9, 0, 0);

    [ObservableProperty]
    private TimeSpan _endTime = new(17, 0, 0);

    [ObservableProperty]
    private string _location = string.Empty;

    [ObservableProperty]
    private string _employeeName = string.Empty;

    /// <summary>Times are real (from the punch card / entered by the user), not a roster estimate.</summary>
    [ObservableProperty]
    private bool _isVerified;

    [ObservableProperty]
    private string _verifiedLabel = string.Empty;

    [ObservableProperty]
    private bool _isExisting;

    [ObservableProperty]
    private bool _isBusy;

    public EditShiftPageModel(
        ShiftRepository shiftRepository,
        EmployeeRepository employeeRepository,
        SettingsRepository settingsRepository,
        ShiftReminderService reminderService,
        AppFormatService formatService,
        LocalizationService loc,
        ModalErrorHandler errorHandler)
    {
        _shiftRepository = shiftRepository;
        _employeeRepository = employeeRepository;
        _settingsRepository = settingsRepository;
        _reminderService = reminderService;
        _formatService = formatService;
        _loc = loc;
        _errorHandler = errorHandler;
    }

    public void ApplyQueryAttributes(IDictionary<string, object> query)
    {
        _shiftId = 0;
        _employeeId = 0;

        if (query.TryGetValue("id", out var idObj) &&
            int.TryParse(idObj?.ToString(), out var id) && id > 0)
            _shiftId = id;

        if (query.TryGetValue("employeeId", out var empObj) &&
            int.TryParse(empObj?.ToString(), out var empId) && empId > 0)
            _employeeId = empId;

        _ = LoadAsync();
    }

    private async Task LoadAsync()
    {
        try
        {
            IsBusy = true;
            var settings = await _settingsRepository.GetAsync();
            _formatService.Apply(settings);
            _loc.SetLanguage(settings.Language);
            ApplyLabels();

            if (_shiftId > 0)
            {
                var shift = await _shiftRepository.GetByIdAsync(_shiftId);
                if (shift is null)
                {
                    await Shell.Current.DisplayAlertAsync(_loc.T("tip"), _loc.T("shift_not_found"), _loc.T("ok"));
                    await Shell.Current.GoToAsync("..");
                    return;
                }

                IsExisting = true;
                PageTitle = _loc.T("shift_edit_title");
                _employeeId = shift.EmployeeId;
                EmployeeName = shift.EmployeeName;
                Date = shift.Date.Date;
                StartTime = shift.StartTime;
                EndTime = shift.EndTime;
                Location = shift.Location ?? string.Empty;
                IsVerified = shift.IsVerified;
                return;
            }

            IsExisting = false;
            PageTitle = _loc.T("shift_add_title");

            Employee? employee = null;
            if (_employeeId > 0)
                employee = (await _employeeRepository.ListAsync()).FirstOrDefault(e => e.Id == _employeeId);

            employee ??= (await _employeeRepository.ListAsync())
                .FirstOrDefault(e => !string.IsNullOrWhiteSpace(settings.CurrentEmployeeName) &&
                                     e.Name.Equals(settings.CurrentEmployeeName, StringComparison.OrdinalIgnoreCase))
                ?? (await _employeeRepository.ListAsync()).FirstOrDefault();

            if (employee is null)
            {
                await Shell.Current.DisplayAlertAsync(_loc.T("tip"), _loc.T("no_employee"), _loc.T("ok"));
                await Shell.Current.GoToAsync("..");
                return;
            }

            _employeeId = employee.Id;
            EmployeeName = employee.Name;
            Date = DateTime.Today;
            StartTime = new TimeSpan(9, 0, 0);
            EndTime = new TimeSpan(17, 0, 0);
            Location = string.Empty;
            IsVerified = false;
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
        DateLabel = _loc.T("shift_date");
        StartLabel = _loc.T("shift_start");
        EndLabel = _loc.T("shift_end");
        LocationLabel = _loc.T("shift_location");
        VerifiedLabel = _loc.T("shift_verified");
        SaveLabel = _loc.T("save");
        CancelLabel = _loc.T("cancel");
    }

    [RelayCommand]
    private async Task SaveAsync()
    {
        if (_employeeId <= 0)
        {
            await Shell.Current.DisplayAlertAsync(_loc.T("tip"), _loc.T("no_employee"), _loc.T("ok"));
            return;
        }

        if (EndTime <= StartTime)
        {
            await Shell.Current.DisplayAlertAsync(_loc.T("tip"), _loc.T("shift_invalid_time"), _loc.T("ok"));
            return;
        }

        try
        {
            IsBusy = true;
            var weekStart = RosterParserService.GetWeekStart(Date.Date, false);
            var shift = new Shift
            {
                Id = _shiftId,
                EmployeeId = _employeeId,
                EmployeeName = EmployeeName,
                Location = Location?.Trim() ?? string.Empty,
                Date = Date.Date,
                StartTime = StartTime,
                EndTime = EndTime,
                WeekStart = weekStart,
                IsVerified = IsVerified
            };

            await _shiftRepository.UpsertAsync(shift);
            await _reminderService.RescheduleAllAsync();
            await Shell.Current.GoToAsync("..");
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
    private Task CancelAsync() => Shell.Current.GoToAsync("..");
}
