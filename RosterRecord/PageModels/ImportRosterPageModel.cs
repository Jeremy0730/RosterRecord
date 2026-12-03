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
    private readonly PunchRecordService _punchRecordService;
    private readonly EmployeeRepository _employeeRepository;
    private readonly ShiftRepository _shiftRepository;
    private readonly SettingsRepository _settingsRepository;
    private readonly ShiftReminderService _reminderService;
    private readonly RosterBackupService _backupService;
    private readonly AppFormatService _formatService;
    private readonly LocalizationService _loc;
    private readonly ModalErrorHandler _errorHandler;
    private List<ParsedRosterEntry> _allShifts = [];
    private List<ParsedPunchRecord> _punchRecords = [];
    private string _rosterOcrText = string.Empty;
    private string _punchOcrText = string.Empty;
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

    [ObservableProperty]
    private string _punchSectionLabel = string.Empty;

    [ObservableProperty]
    private string _punchPickLabel = string.Empty;

    [ObservableProperty]
    private string _punchPreviewLabel = string.Empty;

    [ObservableProperty]
    private ImageSource? _punchPreviewImage;

    [ObservableProperty]
    private bool _hasPunchImage;

    [ObservableProperty]
    private bool _hasPunchRecords;

    [ObservableProperty]
    private string _punchSummaryText = string.Empty;

    [ObservableProperty]
    private List<ParsedPunchRecord> _punchRecordsView = [];

    public ImportRosterPageModel(
        GeminiRosterVisionService geminiService,
        RosterParserService parserService,
        PunchRecordService punchRecordService,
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
        _punchRecordService = punchRecordService;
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
            // Keep the in-progress import week. Resetting to "this week" while roster/punch
            // data is still in memory caused Save to DeleteWeek the wrong week and leave
            // last week's estimated times on the calendar.
            if (_allShifts.Count == 0 && _punchRecords.Count == 0)
                SelectedDate = AlignDateToDayOfWeek(DateTime.Today, WeekConfig.StartDay);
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
        PunchSectionLabel = _loc.T("import_punch_section");
        PunchPickLabel = _loc.T("import_punch_pick");
        PunchPreviewLabel = _loc.T("import_punch_preview");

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

    [RelayCommand]
    private async Task PickPunchImageAsync()
    {
        try
        {
            var result = await FilePicker.Default.PickAsync(new PickOptions
            {
                PickerTitle = _loc.T("import_punch_pick_title"),
                FileTypes = FilePickerFileType.Images
            });

            if (result is null) return;

            await ProcessPunchImageAsync(result.FullPath);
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
                SelectedDate = AlignDateToDayOfWeek(SelectedDate, WeekConfig.StartDay);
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

    private async Task ProcessPunchImageAsync(string path)
    {
        IsBusy = true;
        try
        {
            PunchPreviewImage = ImageSource.FromFile(path);
            HasPunchImage = true;

            var settings = await _settingsRepository.GetAsync();
            if (string.IsNullOrWhiteSpace(settings.GeminiApiKey))
            {
                await Shell.Current.DisplayAlertAsync(
                    _loc.T("import_need_key_title"),
                    _loc.T("import_need_key"),
                    _loc.T("ok"));
                return;
            }

            var bytes = await File.ReadAllBytesAsync(path);
            var result = await _geminiService.RecognizePunchAsync(bytes, settings.GeminiApiKey, settings.GeminiModelId);

            var fallbackName = EmployeeNameMatching.NormalizeRecognizedName(
                SelectedEmployee ?? settings.CurrentEmployeeName);
            foreach (var record in result.Records)
            {
                if (string.IsNullOrWhiteSpace(record.EmployeeName) && !string.IsNullOrWhiteSpace(fallbackName))
                    record.EmployeeName = fallbackName;
                else
                    record.EmployeeName = EmployeeNameMatching.NormalizeRecognizedName(record.EmployeeName);
                record.PeriodStart ??= result.CardWeekStart;
                record.PeriodEnd ??= result.CardWeekEnd;
            }

            if (result.Records.Count == 0)
            {
                _punchOcrText = result.RawText;
                RefreshOcrText();
                await Shell.Current.DisplayAlertAsync(_loc.T("import_fail"), _loc.T("import_punch_none"), _loc.T("ok"));
                return;
            }

            _punchRecords = PunchRecordService.Merge(_punchRecords, result.Records);
            _punchOcrText = result.RawText;

            // Punch-only: align SelectedDate to the card week so preview/save stay on that week.
            // When a roster is already loaded, leave SelectedDate alone (punch rows carry PeriodStart).
            var hasRoster = _allShifts.Any(e => !e.IsOff && !e.IsPunchCreated);
            var punchWeek = result.CardWeekStart
                            ?? _punchRecords.FirstOrDefault(p => p.PeriodStart.HasValue)?.PeriodStart
                            ?? _punchRecords.Where(p => p.HasDate).Select(p => (DateTime?)p.Date).FirstOrDefault();
            if (!hasRoster && punchWeek.HasValue)
            {
                _suppressDateAlignment = true;
                SelectedDate = AlignDateToDayOfWeek(punchWeek.Value, WeekConfig.StartDay);
                _suppressDateAlignment = false;
                HasDetectedDate = true;
                UpdateDetectedPeriodText();
            }

            RefreshOcrText();
            RefreshPreview();
            if (string.IsNullOrWhiteSpace(SelectedEmployee) && EmployeeNames.Count > 0)
                SelectedEmployee = EmployeeNames[0];
        }
        catch (Exception ex)
        {
            await Shell.Current.DisplayAlertAsync(_loc.T("import_fail"), ex.Message, _loc.T("ok"));
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private async Task ApplyPunchToSavedAsync()
    {
        if (_punchRecords.Count == 0)
        {
            await Shell.Current.DisplayAlertAsync(_loc.T("tip"), _loc.T("import_punch_empty"), _loc.T("ok"));
            return;
        }

        try
        {
            IsBusy = true;
            await TryAutoBackupAsync();
            var result = await ApplyPunchesToDatabaseAsync();
            RefreshPunchView(result.Total);

            if (result.Total == 0)
            {
                await Shell.Current.DisplayAlertAsync(_loc.T("tip"), _loc.T("import_punch_no_match"), _loc.T("ok"));
                return;
            }

            await _reminderService.RescheduleAllAsync();
            await Shell.Current.DisplayAlertAsync(
                _loc.T("saved_ok"),
                string.Format(_loc.T("import_punch_apply_ok"), result.Total, result.Updated, result.Created, result.Removed),
                _loc.T("ok"));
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

    private async Task<PunchApplyResult> ApplyPunchesToDatabaseAsync()
    {
        var settings = await _settingsRepository.GetAsync();
        var fallback = SelectedEmployee ?? settings.CurrentEmployeeName;
        return await _punchRecordService.ApplyToSavedShiftsAsync(
            _punchRecords,
            fallback,
            settings.WeekStartDay,
            settings.DefaultHourlyWage);
    }

    private void ApplyPunchesToRoster()
    {
        var matched = 0;
        if (_punchRecords.Count > 0)
        {
            var startDay = WeekConfig.StartDay;
            var week1Start = AlignDateToDayOfWeek(SelectedDate, startDay);
            var periodStart = _punchRecords.FirstOrDefault(p => p.PeriodStart.HasValue)?.PeriodStart;
            var hasRealRoster = _allShifts.Any(s => !s.IsOff && !s.IsPunchCreated);
            // Prefer the punch-card week whenever it is known so preview matches DB apply.
            if (periodStart.HasValue && !hasRealRoster)
                week1Start = AlignDateToDayOfWeek(periodStart.Value, startDay);

            var result = PunchRecordService.ApplyToRosterEntries(_allShifts, _punchRecords, week1Start, startDay);
            matched = result.Total;
            EnsureEmployeeNames(_allShifts.Select(s => s.EmployeeName)
                .Concat(_punchRecords.Select(p => p.EmployeeName)));
        }

        RefreshPunchView(matched);
        UpdateRosterSummary();
    }

    private void EnsureEmployeeNames(IEnumerable<string> extraNames)
    {
        var merged = EmployeeNames
            .Select(EmployeeNameMatching.NormalizeRecognizedName)
            .Where(n => !string.IsNullOrWhiteSpace(n))
            .GroupBy(EmployeeNameMatching.FirstNameKey)
            .Select(g => g.Aggregate(EmployeeNameMatching.PreferCanonical)!)
            .ToList();
        var changed = merged.Count != EmployeeNames.Count
                      || !merged.SequenceEqual(EmployeeNames, StringComparer.Ordinal);

        foreach (var name in extraNames)
        {
            var normalized = EmployeeNameMatching.NormalizeRecognizedName(name);
            if (string.IsNullOrWhiteSpace(normalized))
                continue;

            var index = merged.FindIndex(e => EmployeeNameMatching.Matches(e, normalized));
            if (index < 0)
            {
                merged.Add(normalized);
                changed = true;
                continue;
            }

            var preferred = EmployeeNameMatching.PreferCanonical(merged[index], normalized);
            if (!preferred.Equals(merged[index], StringComparison.Ordinal))
            {
                merged[index] = preferred;
                changed = true;
            }
        }

        if (!changed)
            return;

        EmployeeNames = merged;
        HasEmployees = merged.Count > 0;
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

    private void RefreshPunchView(int? matchedOverride = null)
    {
        PunchRecordsView = _punchRecords.ToList();
        HasPunchRecords = _punchRecords.Count > 0;
        var matched = matchedOverride ?? _punchRecords.Count(p => p.IsMatched);
        PunchSummaryText = HasPunchRecords
            ? string.Format(_loc.T("import_punch_summary"), _punchRecords.Count, matched)
            : string.Empty;
    }

    private void UpdateRosterSummary()
    {
        if (_allShifts.Count == 0)
        {
            SummaryText = string.Empty;
            return;
        }

        var amCount = _allShifts.Count(s => s.ShiftType.Equals("AM", StringComparison.OrdinalIgnoreCase));
        var pmCount = _allShifts.Count(s => s.ShiftType.Equals("PM", StringComparison.OrdinalIgnoreCase));
        var clocked = _allShifts.Count(s => s.IsClockAdjusted);
        var extra = _allShifts.Count(s => s.IsPunchCreated);
        var period = HasMultipleWeeks
            ? (_loc.IsChinese ? "两周" : "2 weeks")
            : (_loc.IsChinese ? "单周" : "1 week");

        var punchNote = HasPunchRecords
            ? (_loc.IsChinese ? "无对应打卡的班次已删除" : "unmatched roster shifts removed")
            : (_loc.IsChinese ? "下班默认 4 小时" : "others default 4h");

        SummaryText = _loc.IsChinese
            ? $"识别到 {EmployeeNames.Count} 位员工，{period}排班（共 {_allShifts.Count} 个班次：中午 AM {amCount}，晚上 PM {pmCount}；已按打卡校正 {clocked} 个，其中新增 {extra} 个。{punchNote}）"
            : $"Detected {EmployeeNames.Count} employees, {period} ({_allShifts.Count} shifts: AM {amCount}, PM {pmCount}; {clocked} punch-corrected including {extra} extra(s); {punchNote})";
    }

    private void RefreshOcrText()
    {
        var parts = new List<string>();
        if (!string.IsNullOrWhiteSpace(_rosterOcrText))
            parts.Add("=== ROSTER ===\n" + _rosterOcrText);
        if (!string.IsNullOrWhiteSpace(_punchOcrText))
            parts.Add("=== PUNCH ===\n" + _punchOcrText);
        OcrText = string.Join("\n\n", parts);
    }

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
        ApplyPunchesToRoster();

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

            const DayOfWeek startDay = WeekConfig.StartDay;
            ParsedEntries = _geminiService.FilterForEmployee(_allShifts, SelectedEmployee, weekFilter, startDay);
    }

    [RelayCommand]
    private async Task SaveAsync()
    {
        // Punch-only imports synthesize IsPunchCreated rows for preview — those must not
        // go through roster Save (DeleteWeek), or the wrong kitchen week can be wiped.
        var hasRoster = _allShifts.Any(e => !e.IsOff && !e.IsPunchCreated);
        var hasPunch = _punchRecords.Count > 0;

        if (!hasRoster && !hasPunch)
        {
            await Shell.Current.DisplayAlertAsync(_loc.T("tip"), _loc.T("import_no_shifts"), _loc.T("ok"));
            return;
        }

        if (!hasRoster && hasPunch)
        {
            await ApplyPunchToSavedAsync();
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

            // Build first so SpecificDate rows reveal their real kitchen weeks (may differ from SelectedDate).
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

            // Always write punch corrections to the DB for the punch-card week. In-memory
            // roster merge alone can miss last week when SelectedDate was reset to this week.
            PunchApplyResult? punchResult = null;
            if (hasPunch)
            {
                punchResult = await ApplyPunchesToDatabaseAsync();
                RefreshPunchView(punchResult.Total);
            }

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

            if (punchResult is { Total: > 0 })
            {
                successMsg += _loc.IsChinese
                    ? $"\n打卡校正：更新 {punchResult.Updated}，新增 {punchResult.Created}，删除 {punchResult.Removed}。"
                    : $"\nPunch corrections: {punchResult.Updated} updated, {punchResult.Created} added, {punchResult.Removed} removed.";
            }
            else if (hasPunch && punchResult is { Total: 0 })
            {
                successMsg += _loc.IsChinese
                    ? "\n注意：打卡未能匹配到已保存班次，日历可能仍显示预估时间。"
                    : "\nNote: punches did not match saved shifts; the calendar may still show estimated times.";
            }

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
