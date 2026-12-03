using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RosterRecord.Data;
using RosterRecord.Models;
using RosterRecord.Services;

namespace RosterRecord.PageModels;

public partial class CalendarDayItem : ObservableObject
{
    public DateTime Date { get; set; }

    [ObservableProperty]
    private string _dayText = string.Empty;

    [ObservableProperty]
    private bool _isCurrentMonth;

    [ObservableProperty]
    private bool _hasShift;

    [ObservableProperty]
    private bool _isSelected;

    [ObservableProperty]
    private bool _isToday;

    [ObservableProperty]
    private bool _isHoliday;

    [ObservableProperty]
    private double _cellOpacity = 1;

    [ObservableProperty]
    private Color _cellBackground = Colors.Transparent;

    [ObservableProperty]
    private Color _dayTextColor = Colors.Black;

    [ObservableProperty]
    private Color _strokeColor = Colors.Transparent;

    [ObservableProperty]
    private double _strokeThickness;

    public void ApplyVisualStyle(bool dark)
    {
        if (IsSelected)
        {
            CellBackground = Color.FromArgb("#3B82F6");
            DayTextColor = Colors.White;
            StrokeColor = Color.FromArgb("#1D4ED8");
            StrokeThickness = IsToday ? 2 : 0;
            return;
        }

        if (HasShift)
        {
            CellBackground = dark ? Color.FromArgb("#14532D") : Color.FromArgb("#DCFCE7");
            DayTextColor = dark ? Color.FromArgb("#86EFAC") : Color.FromArgb("#166534");
        }
        else
        {
            CellBackground = dark ? Color.FromArgb("#1F2937") : Color.FromArgb("#F3F4F6");
            DayTextColor = dark
                ? (IsCurrentMonth ? Color.FromArgb("#E5E7EB") : Color.FromArgb("#6B7280") )
                : (IsCurrentMonth ? Color.FromArgb("#111827") : Color.FromArgb("#9CA3AF"));
        }

        if (IsToday)
        {
            StrokeColor = Color.FromArgb("#2563EB");
            StrokeThickness = 2;
        }
        else if (IsHoliday)
        {
            StrokeColor = Color.FromArgb("#F59E0B");
            StrokeThickness = 1.5;
        }
        else
        {
            StrokeColor = Colors.Transparent;
            StrokeThickness = 0;
        }
    }
}

public sealed class MonthChoiceItem
{
    public MonthChoiceItem(int month, string label) 
    {
        Month = month;
        Label = label;
    }

    public int Month { get; }
    public string Label { get; }
}

public sealed class ScheduleDayShiftItem
{
    public string TimeRange { get; init; } = string.Empty;
    public string LocationDisplay { get; init; } = string.Empty;
    public string WageText { get; init; } = string.Empty;
    public string HoursText { get; init; } = string.Empty;
    public string PayText { get; init; } = string.Empty;
    public string BreakDisplay { get; init; } = string.Empty;
    public bool HasBreak { get; init; }
    public bool HasLocation { get; init; }
}

public partial class SchedulePageModel : ObservableObject
{
    private readonly EmployeeRepository _employeeRepository;
    private readonly ShiftRepository _shiftRepository;
    private readonly SettingsRepository _settingsRepository;
    private readonly ShiftReminderService _reminderService;
    private readonly AppFormatService _formatService;
    private readonly LocalizationService _loc;
    private readonly ModalErrorHandler _errorHandler;
    private List<Shift> _monthShifts = [];
    private bool _suppress;
    private bool _selectTodayOnRebuild;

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
    private string _whoPickerTitle = string.Empty;

    [ObservableProperty]
    private string _selectEmployeeLabel = string.Empty;

    [ObservableProperty]
    private string _noEmployeeText = string.Empty;

    [ObservableProperty]
    private string _emptyText = string.Empty;

    [ObservableProperty]
    private string _todayLabel = string.Empty;

    [ObservableProperty]
    private string _legendShift = string.Empty;

    [ObservableProperty]
    private string _dayDetailTitle = string.Empty;

    [ObservableProperty]
    private DateTime _calendarMonth = new(DateTime.Today.Year, DateTime.Today.Month, 1);

    [ObservableProperty]
    private string _calendarMonthLabel = string.Empty;

    [ObservableProperty]
    private ObservableCollection<CalendarDayItem> _calendarDays = [];

    [ObservableProperty]
    private List<string> _weekdayHeaders = [];

    [ObservableProperty]
    private CalendarDayItem? _selectedDay;

    [ObservableProperty]
    private List<ScheduleDayShiftItem> _selectedDayShifts = [];

    [ObservableProperty]
    private string _selectedDayTitle = string.Empty;

    [ObservableProperty]
    private string _selectedDayHoursText = string.Empty;

    [ObservableProperty]
    private string _selectedDayWageText = string.Empty;

    [ObservableProperty]
    private string _selectedDayPayText = string.Empty;

    [ObservableProperty]
    private bool _hasSelectedDayShifts;

    [ObservableProperty]
    private bool _hasCommonWage;

    [ObservableProperty]
    private bool _isMonthPickerOpen;

    [ObservableProperty]
    private int _pickerYear = DateTime.Today.Year;

    [ObservableProperty]
    private string _pickerYearLabel = string.Empty;

    [ObservableProperty]
    private List<MonthChoiceItem> _monthChoices = [];

    [ObservableProperty]
    private string _pickMonthHint = string.Empty;

    public SchedulePageModel(
        EmployeeRepository employeeRepository,
        ShiftRepository shiftRepository,
        SettingsRepository settingsRepository,
        ShiftReminderService reminderService,
        AppFormatService formatService,
        LocalizationService loc,
        ModalErrorHandler errorHandler)
    {
        _employeeRepository = employeeRepository;
        _shiftRepository = shiftRepository;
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
            ApplyLabels(WeekConfig.StartDay);

            _suppress = true;
            Employees = await _employeeRepository.ListAsync();
            SelectedEmployee = Employees.FirstOrDefault(e =>
                                   !string.IsNullOrWhiteSpace(settings.CurrentEmployeeName) &&
                                   e.Name.Equals(settings.CurrentEmployeeName, StringComparison.OrdinalIgnoreCase))
                               ?? Employees.FirstOrDefault();
            FocusedEmployeeName = SelectedEmployee?.Name ?? string.Empty;
            HasEmployee = SelectedEmployee is not null;
            _suppress = false;

            if (!HasEmployee)
            {
                CalendarDays = [];
                ClearDayDetail();
                return;
            }

            await RebuildCalendarAsync();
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

    private void ApplyLabels(DayOfWeek weekStartDay = WeekConfig.StartDay)
    {
        PageTitle = _loc.T("schedule_title");
        WhoPickerTitle = _loc.T("current_employee");
        SelectEmployeeLabel = _loc.T("select_employee");
        NoEmployeeText = _loc.T("no_employee");
        EmptyText = _loc.T("stats_no_shift");
        TodayLabel = _loc.T("schedule_today");
        LegendShift = _loc.T("stats_legend_shift");
        DayDetailTitle = _loc.T("stats_day_detail");
        PickMonthHint = _loc.T("schedule_pick_month");
        WeekdayHeaders = BuildWeekdayHeaders(weekStartDay);
        RefreshMonthChoices();
        PickerYearLabel = PickerYear.ToString();
    }

    private List<string> BuildWeekdayHeaders(DayOfWeek weekStartDay)
    {
        var headers = new List<string>(7);
        for (var i = 0; i < 7; i++)
        {
            var day = (DayOfWeek)(((int)weekStartDay + i) % 7);
            var header = _loc.IsChinese
                ? day switch
                {
                    DayOfWeek.Monday => "一",
                    DayOfWeek.Tuesday => "二",
                    DayOfWeek.Wednesday => "三",
                    DayOfWeek.Thursday => "四",
                    DayOfWeek.Friday => "五",
                    DayOfWeek.Saturday => "六",
                    DayOfWeek.Sunday => "日",
                    _ => day.ToString()[..1]
                }
                : day switch
                {
                    DayOfWeek.Monday => "Mon",
                    DayOfWeek.Tuesday => "Tue",
                    DayOfWeek.Wednesday => "Wed",
                    DayOfWeek.Thursday => "Thu",
                    DayOfWeek.Friday => "Fri",
                    DayOfWeek.Saturday => "Sat",
                    DayOfWeek.Sunday => "Sun",
                    _ => day.ToString()[..3]
                };
            headers.Add(header);
        }
        return headers;
    }

    private void RefreshMonthChoices()
    {
        MonthChoices = Enumerable.Range(1, 12)
            .Select(m => new MonthChoiceItem(
                m,
                _loc.IsChinese
                    ? $"{m}月"
                    : new DateTime(2000, m, 1).ToString("MMM")))
            .ToList();
    }

    private void ClearDayDetail()
    {
        SelectedDayShifts = [];
        SelectedDayTitle = string.Empty;
        SelectedDayHoursText = string.Empty;
        SelectedDayWageText = string.Empty;
        SelectedDayPayText = string.Empty;
        HasSelectedDayShifts = false;
        HasCommonWage = false;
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
            await RebuildCalendarAsync();
        }
        catch (Exception ex)
        {
            _errorHandler.HandleError(ex);
        }
    }

    partial void OnCalendarMonthChanged(DateTime value)
    {
        if (_suppress) return;
        _ = RebuildCalendarAsync();
    }

    [RelayCommand]
    private void PrevMonth() =>
        CalendarMonth = CalendarMonth.AddMonths(-1);

    [RelayCommand]
    private void NextMonth() =>
        CalendarMonth = CalendarMonth.AddMonths(1);

    [RelayCommand]
    private void OpenMonthPicker()
    {
        PickerYear = CalendarMonth.Year;
        PickerYearLabel = PickerYear.ToString();
        RefreshMonthChoices();
        IsMonthPickerOpen = true;
    }

    [RelayCommand]
    private void CloseMonthPicker() => IsMonthPickerOpen = false;

    [RelayCommand]
    private void PrevPickerYear()
    {
        PickerYear--;
        PickerYearLabel = PickerYear.ToString();
    }

    [RelayCommand]
    private void NextPickerYear()
    {
        PickerYear++;
        PickerYearLabel = PickerYear.ToString();
    }

    [RelayCommand]
    private void SelectMonth(MonthChoiceItem? month)
    {
        if (month is null) return;
        IsMonthPickerOpen = false;
        CalendarMonth = new DateTime(PickerYear, month.Month, 1);
    }

    [RelayCommand]
    private void GoToday()
    {
        IsMonthPickerOpen = false;
        _selectTodayOnRebuild = true;
        var target = new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1);
        if (CalendarMonth.Year == target.Year && CalendarMonth.Month == target.Month)
            _ = RebuildCalendarAsync();
        else
            CalendarMonth = target;
    }

    [RelayCommand]
    private void SelectDay(CalendarDayItem? day)
    {
        if (day is null) return;
        var dark = Application.Current?.RequestedTheme == AppTheme.Dark;
        SelectedDay = day;
        foreach (var item in CalendarDays)
        {
            item.IsSelected = ReferenceEquals(item, day);
            item.ApplyVisualStyle(dark);
        }
        LoadSelectedDay();
    }

    private async Task RebuildCalendarAsync()
    {
        if (SelectedEmployee is null)
        {
            CalendarDays = [];
            _monthShifts = [];
            ClearDayDetail();
            _selectTodayOnRebuild = false;
            return;
        }

        try
        {
            IsBusy = true;
            var monthStart = new DateTime(CalendarMonth.Year, CalendarMonth.Month, 1);
            var monthEnd = monthStart.AddMonths(1).AddDays(-1);
            CalendarMonthLabel = monthStart.ToString(_loc.IsChinese ? "yyyy年M月" : "MMMM yyyy");

            _monthShifts = await _shiftRepository.GetByEmployeeRangeAsync(
                SelectedEmployee.Id, monthStart, monthEnd);
            var shiftDates = _monthShifts.Select(s => s.Date.Date).ToHashSet();

            var settings = await _settingsRepository.GetAsync();
            const DayOfWeek weekStartDay = WeekConfig.StartDay;
            WeekdayHeaders = BuildWeekdayHeaders(weekStartDay);

            var offset = ((int)monthStart.DayOfWeek - (int)weekStartDay + 7) % 7;
            var gridStart = monthStart.AddDays(-offset);
            var previousSelected = _selectTodayOnRebuild ? DateTime.Today : SelectedDay?.Date.Date;
            _selectTodayOnRebuild = false;
            var dark = Application.Current?.RequestedTheme == AppTheme.Dark;

            var days = new ObservableCollection<CalendarDayItem>();
            for (var i = 0; i < 42; i++)
            {
                var date = gridStart.AddDays(i);
                var item = new CalendarDayItem
                {
                    Date = date,
                    DayText = date.Day.ToString(),
                    IsCurrentMonth = date.Month == monthStart.Month,
                    HasShift = shiftDates.Contains(date.Date),
                    IsToday = date.Date == DateTime.Today,
                    IsHoliday = _formatService.IsPublicHoliday(date),
                    IsSelected = previousSelected == date.Date,
                    CellOpacity = date.Month == monthStart.Month ? 1.0 : 0.42
                };
                item.ApplyVisualStyle(dark);
                days.Add(item);
            }

            CalendarDays = days;

            var preferred = days.FirstOrDefault(d => d.IsSelected && d.IsCurrentMonth)
                            ?? days.FirstOrDefault(d => d.IsToday && d.IsCurrentMonth)
                            ?? days.FirstOrDefault(d => d.HasShift && d.IsCurrentMonth)
                            ?? days.FirstOrDefault(d => d.IsCurrentMonth);

            if (preferred is not null)
            {
                foreach (var item in days)
                {
                    item.IsSelected = ReferenceEquals(item, preferred);
                    item.ApplyVisualStyle(dark);
                }
                SelectedDay = preferred;
                LoadSelectedDay();
            }
        }
        catch (Exception ex)
        {
            _errorHandler.HandleError(ex);
            _selectTodayOnRebuild = false;
        }
        finally
        {
            IsBusy = false;
        }
    }

    private void LoadSelectedDay()
    {
        if (SelectedEmployee is null || SelectedDay is null)
        {
            ClearDayDetail();
            return;
        }

        var date = SelectedDay.Date.Date;
        var dayShifts = _monthShifts
            .Where(s => s.Date.Date == date)
            .OrderBy(s => s.StartTime)
            .ToList();

        SelectedDayTitle = _formatService.FormatDate(date);
        if (SelectedDay.IsHoliday)
        {
            var name = _formatService.GetHolidayName(date);
            if (!string.IsNullOrWhiteSpace(name))
                SelectedDayTitle += $" · {name}";
        }

        if (dayShifts.Count == 0)
        {
            SelectedDayShifts = [];
            SelectedDayHoursText = string.Empty;
            SelectedDayWageText = string.Empty;
            SelectedDayPayText = string.Empty;
            HasSelectedDayShifts = false;
            HasCommonWage = false;
            return;
        }

        var weekdayWage = SelectedEmployee.HourlyWage > 0
            ? SelectedEmployee.HourlyWage
            : _formatService.Current.DefaultHourlyWage;
        var rules = _formatService.Current.UnpaidBreakRules;

        var totalPaid = TimeSpan.Zero;
        decimal totalPay = 0;
        decimal? commonRate = null;
        var rows = new List<ScheduleDayShiftItem>();

        foreach (var shift in dayShifts)
        {
            _formatService.ApplyDisplay(shift);
            var rate = ShiftPayCalculator.GetHourlyRate(shift, weekdayWage, _formatService.ResolveHourlyWage);
            var paid = ShiftPayCalculator.GetPaidDuration(shift, rules);
            var pay = ShiftPayCalculator.GetPay(shift, weekdayWage, rules, _formatService.ResolveHourlyWage);
            totalPaid += paid;
            totalPay += pay;
            commonRate = commonRate is null ? rate : (commonRate == rate ? rate : null);

            rows.Add(new ScheduleDayShiftItem
            {
                TimeRange = shift.TimeRange,
                LocationDisplay = shift.LocationDisplay,
                HasLocation = !string.IsNullOrWhiteSpace(shift.Location),
                BreakDisplay = shift.BreakDisplay,
                HasBreak = shift.HasBreak,
                WageText = $"{_loc.T("hourly_rate")}: ¥{rate:F2}",
                HoursText = $"{_loc.T("hours")}: {_formatService.FormatWorkedHours(paid)}",
                PayText = $"{_loc.T("pay")}: ¥{pay:F2}"
            });
        }

        SelectedDayShifts = rows;
        HasSelectedDayShifts = true;
        SelectedDayHoursText = $"{_loc.T("hours")}: {_formatService.FormatWorkedHours(totalPaid)}";
        if (commonRate is decimal rateOnly)
        {
            HasCommonWage = true;
            SelectedDayWageText = $"{_loc.T("hourly_rate")}: ¥{rateOnly:F2}";
        }
        else
        {
            HasCommonWage = false;
            SelectedDayWageText = string.Empty;
        }

        SelectedDayPayText = $"{_loc.T("day_total_pay")}: ¥{totalPay:F2}";
    }
}
