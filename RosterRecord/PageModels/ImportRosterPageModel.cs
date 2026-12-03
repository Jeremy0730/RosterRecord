using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RosterRecord.Data;
using RosterRecord.Models;
using RosterRecord.Services;

namespace RosterRecord.PageModels;

public sealed class DayOfWeekOptionItem
{
    public DayOfWeek Day { get; }
    public string Display { get; }

    public DayOfWeekOptionItem(DayOfWeek day, string display)
    {
        Day = day;
        Display = display;
    }

    public override string ToString() => Display;
}

public partial class ImportRosterPageModel : ObservableObject
{
    private readonly GeminiRosterVisionService _geminiService;
    private readonly RosterParserService _parserService;
    private readonly EmployeeRepository _employeeRepository;
    private readonly ShiftRepository _shiftRepository;
    private readonly SettingsRepository _settingsRepository;
    private readonly ShiftReminderService _reminderService;
    private readonly RosterBackupService _backupService;
    private readonly AppFormatService _formatService;
    private readonly LocalizationService _loc;
    private readonly ModalErrorHandler _errorHandler;
    private List<ParsedRosterEntry> _allShifts = [];
    private string _rosterOcrText = string.Empty;
    private bool _suppressDateAlignment;

    [ObservableProperty]
    private ImageSource? _previewImage;

    [ObservableProperty]
    private string _ocrText = string.Empty;

    [ObservableProperty]
    private List<string> _employeeNames = [];

    [ObservableProperty]
    private bool _hasEmployees;

    [ObservableProperty]
    private string? _selectedEmployee;

    [ObservableProperty]
    private DateTime _selectedDate = DateTime.Today;

    [ObservableProperty]
    private List<DayOfWeekOptionItem> _dayOfWeekOptions = [];

    [ObservableProperty]
    private DayOfWeekOptionItem? _selectedDayOfWeekOption;

    [ObservableProperty]
    private List<string> _weekScopeOptions = [];

    [ObservableProperty]
    private string? _selectedWeekScope;

    [ObservableProperty]
    private bool _hasMultipleWeeks;

    [ObservableProperty]
    private string _summaryText = string.Empty;

    [ObservableProperty]
    private List<ParsedRosterEntry> _parsedEntries = [];

    [ObservableProperty]
    private bool _isBusy;

    [ObservableProperty]
    private bool _hasImage;

    [ObservableProperty]
    private string _pageTitle = string.Empty;

    [ObservableProperty]
    private string _pickImageLabel = string.Empty;

    [ObservableProperty]
    private string _employeesLabel = string.Empty;

    [ObservableProperty]
    private string _pickEmployeeTitle = string.Empty;

    [ObservableProperty]
    private string _detectedPeriodText = string.Empty;

    [ObservableProperty]
    private bool _hasDetectedDate;

    [ObservableProperty]
    private string _previewLabel = string.Empty;

    [ObservableProperty]
    private string _saveLabel = string.Empty;

    [ObservableProperty]
    private string _emptyPreviewText = string.Empty;

    [ObservableProperty]
    private string _rosterSectionLabel = string.Empty;

    /// <summary>0 = this week, 1 = next week. Rosters carry no dates, so this picks the week to save into.</summary>
    [ObservableProperty]
    private int _weekIndex = 1;

    [ObservableProperty]
    private List<string> _weekOptions = [];

    [ObservableProperty]
    private string _periodLabel = string.Empty;

    [ObservableProperty]
    private string _periodPickerTitle = string.Empty;

    public ImportRosterPageModel(
        GeminiRosterVisionService geminiService,
        RosterParserService parserService,
        EmployeeRepository employeeRepository,
        ShiftRepository shiftRepository,
        SettingsRepository settingsRepository,
        ShiftReminderService reminderService,
        RosterBackupService backupService,
        AppFormatService formatService,
        LocalizationService loc,
        ModalErrorHandler errorHandler)
    {
        _geminiService = geminiService;
        _parserService = parserService;
        _employeeRepository = employeeRepository;
        _shiftRepository = shiftRepository;
        _settingsRepository = settingsRepository;
        _reminderService = reminderService;
        _backupService = backupService;
        _formatService = formatService;
        _loc = loc;
        _errorHandler = errorHandler;
        ApplyLabels();
    }

    public async Task OnAppearingAsync()
    {
        try
        {
            var settings = await _settingsRepository.GetAsync();
            _loc.SetLanguage(settings.Language);
            ApplyLabels();
            await _employeeRepository.MergeDuplicateFirstNamesAsync();

            _suppressDateAlignment = true;
            SelectedDayOfWeekOption = DayOfWeekOptions.FirstOrDefault(o => o.Day == WeekConfig.StartDay)
                                      ?? DayOfWeekOptions.FirstOrDefault();
            // Keep the in-progress import week; resetting it while a roster is loaded
            // would make Save clear the wrong week.
            if (_allShifts.Count == 0)
            {
                WeekIndex = 1;
                HasDetectedDate = false;
                SelectedDate = PickerWeekStart();
            }
            _suppressDateAlignment = false;
            UpdateDetectedPeriodText();
        }
        catch (Exception ex)
        {
            _errorHandler.HandleError(ex);
            ApplyLabels();
        }
    }

    private static DateTime AlignDateToDayOfWeek(DateTime date, DayOfWeek targetDay)
    {
        var diff = ((int)date.DayOfWeek - (int)targetDay + 7) % 7;
        return date.Date.AddDays(-diff);
    }

    /// <summary>Monday of this week or next week, per <see cref="WeekIndex"/>.</summary>
    private DateTime PickerWeekStart() =>
        RosterParserService.GetWeekStart(DateTime.Today, WeekIndex == 1, WeekConfig.StartDay);

    [RelayCommand]
    private Task AppearingAsync() => OnAppearingAsync();

    private void ApplyLabels()
    {
        PageTitle = _loc.T("import_title");
        PickImageLabel = _loc.T("import_pick");
        EmployeesLabel = _loc.T("import_employees");
        PickEmployeeTitle = _loc.T("import_preview_employee");
        PreviewLabel = _loc.T("import_preview");
        SaveLabel = _loc.T("import_save");
        EmptyPreviewText = _loc.T("import_preview_empty");
        RosterSectionLabel = _loc.T("import_roster_section");
        PeriodLabel = _loc.T("import_period");
        PeriodPickerTitle = _loc.T("schedule_period");

        List<string> weekOptions = [_loc.T("this_week"), _loc.T("next_week")];
        if (!weekOptions.SequenceEqual(WeekOptions))
        {
            var keep = WeekIndex is 0 or 1 ? WeekIndex : 1;
            WeekOptions = weekOptions;
            WeekIndex = keep;
        }

        var currentSelectedDay = SelectedDayOfWeekOption?.Day;
        DayOfWeekOptions =
        [
            new DayOfWeekOptionItem(DayOfWeek.Monday, _loc.IsChinese ? "周一 (Monday)" : "Monday"),
            new DayOfWeekOptionItem(DayOfWeek.Tuesday, _loc.IsChinese ? "周二 (Tuesday)" : "Tuesday"),
            new DayOfWeekOptionItem(DayOfWeek.Wednesday, _loc.IsChinese ? "周三 (Wednesday)" : "Wednesday"),
            new DayOfWeekOptionItem(DayOfWeek.Thursday, _loc.IsChinese ? "周四 (Thursday)" : "Thursday"),
            new DayOfWeekOptionItem(DayOfWeek.Friday, _loc.IsChinese ? "周五 (Friday)" : "Friday"),
            new DayOfWeekOptionItem(DayOfWeek.Saturday, _loc.IsChinese ? "周六 (Saturday)" : "Saturday"),
            new DayOfWeekOptionItem(DayOfWeek.Sunday, _loc.IsChinese ? "周日 (Sunday)" : "Sunday"),
        ];

        if (currentSelectedDay.HasValue)
        {
            SelectedDayOfWeekOption = DayOfWeekOptions.FirstOrDefault(o => o.Day == currentSelectedDay.Value)
                                      ?? DayOfWeekOptions[0];
        }

        WeekScopeOptions =
        [
            _loc.T("import_week_scope_both"),
            _loc.T("import_week_scope_w1"),
            _loc.T("import_week_scope_w2")
        ];

        if (string.IsNullOrWhiteSpace(SelectedWeekScope))
        {
            SelectedWeekScope = WeekScopeOptions[0];
        }
    }

    [RelayCommand]
    private async Task PickImageAsync()
    {
        try
        {
            var result = await FilePicker.Default.PickAsync(new PickOptions
            {
                PickerTitle = _loc.T("import_pick_title"),
                FileTypes = FilePickerFileType.Images
            });

            if (result is null) return;

            await ProcessImageAsync(result.FullPath);
        }
        catch (Exception ex)
        {
            _errorHandler.HandleError(ex);
        }
    }

    private async Task ProcessImageAsync(string path)
    {
        IsBusy = true;
        try
        {
            PreviewImage = ImageSource.FromFile(path);
            HasImage = true;

            var settings = await _settingsRepository.GetAsync();
            if (string.IsNullOrWhiteSpace(settings.GeminiApiKey))
            {
                OcrText = string.Empty;
                EmployeeNames = [];
                HasEmployees = false;
                ParsedEntries = [];
                _allShifts = [];
                SummaryText = string.Empty;
                await Shell.Current.DisplayAlertAsync(
                    _loc.T("import_need_key_title"),
                    _loc.T("import_need_key"),
                    _loc.T("ok"));
                return;
            }

            var bytes = await File.ReadAllBytesAsync(path);
            var result = await _geminiService.RecognizeAsync(bytes, settings.GeminiApiKey, settings.GeminiModelId);

            _allShifts = result.Shifts;
            _rosterOcrText = result.RawText;
            RefreshOcrText();
            EmployeeNames = result.EmployeeNames;
            HasEmployees = EmployeeNames.Count > 0;
            HasMultipleWeeks = result.HasTwoWeeks || _allShifts.Any(s => s.WeekNumber > 1);

            // Auto-detect start date from roster header / entries; week starts on WeekConfig.StartDay (Monday).
            if (result.Week1StartDate.HasValue)
            {
                _suppressDateAlignment = true;
                SelectedDate = AlignDateToDayOfWeek(result.Week1StartDate.Value, WeekConfig.StartDay);
                _suppressDateAlignment = false;
                HasDetectedDate = true;
            }
            else if (_allShifts.Any(s => s.SpecificDate.HasValue))
            {
                var minDate = _allShifts.Where(s => s.SpecificDate.HasValue).Min(s => s.SpecificDate!.Value);
                _suppressDateAlignment = true;
                SelectedDate = AlignDateToDayOfWeek(minDate, WeekConfig.StartDay);
                _suppressDateAlignment = false;
                HasDetectedDate = true;
            }
            else
            {
                SelectedDate = PickerWeekStart();
                HasDetectedDate = false;
            }

            UpdateDetectedPeriodText(result);

            SelectedWeekScope = HasMultipleWeeks ? WeekScopeOptions[0] : WeekScopeOptions[1];

            SelectedEmployee = !string.IsNullOrWhiteSpace(settings.CurrentEmployeeName)
                ? EmployeeNames.FirstOrDefault(n =>
                      EmployeeNameMatching.Matches(n, settings.CurrentEmployeeName))
                  ?? EmployeeNames.FirstOrDefault()
                : EmployeeNames.FirstOrDefault();

            RefreshPreview();
        }
        catch (Exception ex)
        {
            _allShifts = [];
            EmployeeNames = [];
            HasEmployees = false;
            ParsedEntries = [];
            _rosterOcrText = string.Empty;
            RefreshOcrText();
            SummaryText = string.Empty;
            await Shell.Current.DisplayAlertAsync(_loc.T("import_fail"), ex.Message, _loc.T("ok"));
        }
        finally
        {
            IsBusy = false;
        }
    }

    private async Task TryAutoBackupAsync()
    {
        try
        {
            await _backupService.CreateAutoBackupAsync();
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Auto backup failed: {ex}");
        }
    }

    private void UpdateRosterSummary()
    {
        if (_allShifts.Count == 0)
        {
            SummaryText = string.Empty;
            return;
        }

        var stores = _allShifts
            .Select(s => s.Location?.Trim())
            .Where(l => !string.IsNullOrWhiteSpace(l))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Count();

        SummaryText = _loc.IsChinese
            ? $"识别到 {EmployeeNames.Count} 位员工、{stores} 个门店，共 {_allShifts.Count} 个班次（上下班时间按班表）。"
            : $"Detected {EmployeeNames.Count} employees across {stores} stores, {_allShifts.Count} shifts (times as rostered).";
    }

    private void RefreshOcrText() => OcrText = _rosterOcrText;

    private void UpdateDetectedPeriodText(GeminiRosterResult? result = null)
    {
        var start = SelectedDate;
        if (HasMultipleWeeks)
        {
            var end = (result?.Week2StartDate ?? start.AddDays(7)).AddDays(6);
            DetectedPeriodText = $"{_formatService.FormatDate(start)} ~ {_formatService.FormatDate(end)} (共 2 周)";
        }
        else
        {
            var end = start.AddDays(6);
            DetectedPeriodText = $"{_formatService.FormatDate(start)} ~ {_formatService.FormatDate(end)} (单周)";
        }
    }

    partial void OnSelectedEmployeeChanged(string? value) => RefreshPreview();

    partial void OnWeekIndexChanged(int value)
    {
        if (value is not (0 or 1))
            return;

        HasDetectedDate = false;
        SelectedDate = PickerWeekStart();
        UpdateDetectedPeriodText();
    }

    partial void OnSelectedDateChanged(DateTime value)
    {
        if (_suppressDateAlignment) return;
        UpdateDetectedPeriodText();
        RefreshPreview();
    }

    partial void OnSelectedDayOfWeekOptionChanged(DayOfWeekOptionItem? value)
    {
        if (_suppressDateAlignment || value is null) return;
        if (!HasDetectedDate)
        {
            SelectedDate = AlignDateToDayOfWeek(SelectedDate, value.Day);
        }
        UpdateDetectedPeriodText();
        RefreshPreview();
    }

    partial void OnSelectedWeekScopeChanged(string? value)
    {
        UpdateDetectedPeriodText();
        RefreshPreview();
    }

    private void RefreshPreview()
    {
        UpdateRosterSummary();

        if (string.IsNullOrWhiteSpace(SelectedEmployee) || _allShifts.Count == 0)
        {
            ParsedEntries = [];
            return;
        }

        int? weekFilter = null;
        if (SelectedWeekScope == _loc.T("import_week_scope_w1"))
            weekFilter = 1;
        else if (SelectedWeekScope == _loc.T("import_week_scope_w2"))
            weekFilter = 2;

        ParsedEntries = _geminiService.FilterForEmployee(_allShifts, SelectedEmployee, weekFilter, WeekConfig.StartDay);
    }

    [RelayCommand]
    private async Task SaveAsync()
    {
        if (!_allShifts.Any(e => !e.IsOff))
        {
            await Shell.Current.DisplayAlertAsync(_loc.T("tip"), _loc.T("import_no_shifts"), _loc.T("ok"));
            return;
        }

        try
        {
            IsBusy = true;
            await TryAutoBackupAsync();
            var settings = await _settingsRepository.GetAsync();
            var startDay = WeekConfig.StartDay;

            // Determine which weeks to save
            var saveWeek1 = true;
            var saveWeek2 = HasMultipleWeeks && (SelectedWeekScope == _loc.T("import_week_scope_both") || SelectedWeekScope == _loc.T("import_week_scope_w2"));
            if (SelectedWeekScope == _loc.T("import_week_scope_w2"))
                saveWeek1 = false;

            var week1Start = AlignDateToDayOfWeek(SelectedDate, startDay);
            var week2Start = week1Start.AddDays(7);

            var employeeNames = EmployeeNames
                .Where(n => !string.IsNullOrWhiteSpace(n))
                .GroupBy(n => EmployeeNameMatching.FirstNameKey(n))
                .Select(g => g.Aggregate(EmployeeNameMatching.PreferCanonical)!)
                .ToList();

            var resolvedEmployees = new List<Employee>();
            foreach (var name in employeeNames)
            {
                await _employeeRepository.EnsureExistsAsync(name, settings.DefaultHourlyWage);
                var employee = await _employeeRepository.GetByNameAsync(name);
                if (employee is null) continue;
                if (resolvedEmployees.Any(e => e.Id == employee.Id))
                    continue;

                resolvedEmployees.Add(employee);
            }

            if (resolvedEmployees.Count == 0)
            {
                await Shell.Current.DisplayAlertAsync(_loc.T("tip"), _loc.T("import_no_shifts"), _loc.T("ok"));
                return;
            }

            // Build first so SpecificDate rows reveal their real weeks (may differ from SelectedDate).
            var allShiftsToSave = new List<Shift>();
            foreach (var employee in resolvedEmployees)
            {
                if (saveWeek1)
                {
                    var w1Entries = _geminiService.FilterForEmployee(_allShifts, employee.Name, weekFilter: 1, weekStartDay: startDay);
                    allShiftsToSave.AddRange(_parserService.ToShifts(w1Entries, employee, week1Start, startDay));
                }

                if (saveWeek2)
                {
                    var w2Entries = _geminiService.FilterForEmployee(_allShifts, employee.Name, weekFilter: 2, weekStartDay: startDay);
                    allShiftsToSave.AddRange(_parserService.ToShifts(w2Entries, employee, week2Start, startDay));
                }
            }

            var weeksToClear = allShiftsToSave.Select(s => s.WeekStart.Date).ToHashSet();
            if (saveWeek1)
                weeksToClear.Add(week1Start.Date);
            if (saveWeek2)
                weeksToClear.Add(week2Start.Date);

            var weekList = weeksToClear.OrderBy(d => d).ToList();
            var periodDesc = weekList.Count == 0
                ? _formatService.FormatDate(week1Start)
                : weekList.Count == 1
                    ? $"{_formatService.FormatDate(weekList[0])} ~ {_formatService.FormatDate(weekList[0].AddDays(6))}"
                    : $"{_formatService.FormatDate(weekList[0])} ~ {_formatService.FormatDate(weekList[^1].AddDays(6))} ({weekList.Count}周)";

            var existingTotal = 0;
            foreach (var employee in resolvedEmployees)
            {
                foreach (var week in weekList)
                    existingTotal += (await _shiftRepository.GetByEmployeeWeekAsync(employee.Id, week)).Count;
            }

            if (existingTotal > 0)
            {
                IsBusy = false;
                var overwrite = await Shell.Current.DisplayAlertAsync(
                    _loc.T("import_overwrite_title"),
                    string.Format(_loc.T("import_overwrite_msg_all"), resolvedEmployees.Count, periodDesc, existingTotal),
                    _loc.T("import_overwrite"),
                    _loc.T("cancel"));
                if (!overwrite)
                    return;

                IsBusy = true;
            }

            foreach (var employee in resolvedEmployees)
            {
                foreach (var week in weekList)
                    await _shiftRepository.DeleteWeekAsync(employee.Id, week);
            }

            await _shiftRepository.SaveShiftsAsync(allShiftsToSave);

            settings = await _settingsRepository.GetAsync();
            settings.WeekStartDay = WeekConfig.StartDay;
            if (!string.IsNullOrWhiteSpace(SelectedEmployee) &&
                resolvedEmployees.Any(e => EmployeeNameMatching.Matches(e.Name, SelectedEmployee)))
            {
                var selected = EmployeeNameMatching.FindBestMatch(resolvedEmployees, e => e.Name, SelectedEmployee);
                settings.CurrentEmployeeName = selected?.Name ?? SelectedEmployee.Trim();
            }
            else if (string.IsNullOrWhiteSpace(settings.CurrentEmployeeName) ||
                     !resolvedEmployees.Any(e => EmployeeNameMatching.Matches(e.Name, settings.CurrentEmployeeName)))
            {
                settings.CurrentEmployeeName = resolvedEmployees[0].Name;
            }

            await _settingsRepository.SaveAsync(settings);

            await _reminderService.RescheduleAllAsync();

            var successMsg = _loc.IsChinese
                ? $"已成功保存 {resolvedEmployees.Count} 名员工在 {periodDesc} 的班表（共 {allShiftsToSave.Count} 条班次）！"
                : $"Successfully saved roster for {resolvedEmployees.Count} employees covering {periodDesc} ({allShiftsToSave.Count} shifts total)!";

            await Shell.Current.DisplayAlertAsync(
                _loc.T("saved_ok"),
                successMsg,
                _loc.T("ok"));
            await Shell.Current.GoToAsync("//main");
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
