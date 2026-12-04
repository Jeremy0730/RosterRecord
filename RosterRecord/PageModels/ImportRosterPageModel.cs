using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RosterRecord.Data;
using RosterRecord.Models;
using RosterRecord.Services;

namespace RosterRecord.PageModels;

public partial class ImportRosterPageModel : ObservableObject
{
    private readonly GeminiRosterVisionService _geminiService;
    private readonly RosterParserService _parserService;
    private readonly EmployeeRepository _employeeRepository;
    private readonly ShiftRepository _shiftRepository;
    private readonly SettingsRepository _settingsRepository;
    private readonly ShiftReminderService _reminderService;
    private readonly RosterBackupService _backupService;
    private readonly LocalizationService _loc;
    private readonly ModalErrorHandler _errorHandler;
    private List<ParsedRosterEntry> _allShifts = [];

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
    private int _weekIndex;

    public bool IsThisWeek => WeekIndex == 0;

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
    private string _takePhotoLabel = string.Empty;

    [ObservableProperty]
    private string _employeesLabel = string.Empty;

    [ObservableProperty]
    private string _pickEmployeeTitle = string.Empty;

    [ObservableProperty]
    private string _periodLabel = string.Empty;

    [ObservableProperty]
    private string _periodPickerTitle = string.Empty;

    [ObservableProperty]
    private string _previewLabel = string.Empty;

    [ObservableProperty]
    private string _saveLabel = string.Empty;

    [ObservableProperty]
    private string _ocrPlaceholder = string.Empty;

    [ObservableProperty]
    private List<string> _weekOptions = [];

    public ImportRosterPageModel(
        GeminiRosterVisionService geminiService,
        RosterParserService parserService,
        EmployeeRepository employeeRepository,
        ShiftRepository shiftRepository,
        SettingsRepository settingsRepository,
        ShiftReminderService reminderService,
        RosterBackupService backupService,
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
        }
        catch (Exception ex)
        {
            _errorHandler.HandleError(ex);
            ApplyLabels();
        }
    }

    [RelayCommand]
    private Task AppearingAsync() => OnAppearingAsync();

    private void ApplyLabels()
    {
        PageTitle = _loc.T("import_title");
        PickImageLabel = _loc.T("import_pick");
        TakePhotoLabel = _loc.T("import_camera");
        EmployeesLabel = _loc.T("import_employees");
        PickEmployeeTitle = _loc.T("import_preview_employee");
        PeriodLabel = _loc.T("import_period");
        PeriodPickerTitle = _loc.T("schedule_period");
        PreviewLabel = _loc.T("import_preview");
        SaveLabel = _loc.T("import_save_all");
        OcrPlaceholder = _loc.T("import_ocr_placeholder");
        WeekOptions = [_loc.T("this_week"), _loc.T("next_week")];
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

            await ProcessImageAsync(result);
        }
        catch (Exception ex)
        {
            _errorHandler.HandleError(ex);
        }
    }

    [RelayCommand]
    private async Task TakePhotoAsync()
    {
        try
        {
            if (!MediaPicker.Default.IsCaptureSupported)
            {
                await Shell.Current.DisplayAlertAsync(_loc.T("tip"), _loc.T("import_no_camera"), _loc.T("ok"));
                return;
            }

            var photo = await MediaPicker.Default.CapturePhotoAsync();
            if (photo is null) return;

            await ProcessImageAsync(photo);
        }
        catch (Exception ex)
        {
            _errorHandler.HandleError(ex);
        }
    }

    /// <summary>
    /// Reads the picked photo through its stream. On iOS, FullPath of a photo-library pick may point
    /// to a file that doesn't exist (IO_FileNotFound), so never read it by path.
    /// </summary>
    private static async Task<byte[]> ReadAllBytesAsync(FileResult file)
    {
        await using var stream = await file.OpenReadAsync();
        using var ms = new MemoryStream();
        await stream.CopyToAsync(ms);
        return ms.ToArray();
    }

    private async Task ProcessImageAsync(FileResult file)
    {
        IsBusy = true;
        try
        {
            var bytes = await ReadAllBytesAsync(file);
            PreviewImage = ImageSource.FromStream(() => new MemoryStream(bytes));
            HasImage = true;

            var settings = await _settingsRepository.GetAsync();
            if (string.IsNullOrWhiteSpace(settings.GeminiApiKey))
            {
                OcrText = string.Empty;
                EmployeeNames = [];
                HasEmployees = false;
                ParsedEntries = [];
                _allShifts = [];
                await Shell.Current.DisplayAlertAsync(
                    _loc.T("import_need_key_title"),
                    _loc.T("import_need_key"),
                    _loc.T("ok"));
                return;
            }

            var result = await _geminiService.RecognizeAsync(
                bytes,
                settings.GeminiApiKey,
                settings.GeminiModel);

            _allShifts = result.Shifts;
            OcrText = result.RawText;
            EmployeeNames = result.EmployeeNames;
            HasEmployees = EmployeeNames.Count > 0;
            SelectedEmployee = !string.IsNullOrWhiteSpace(settings.CurrentEmployeeName)
                ? EmployeeNames.FirstOrDefault(n =>
                      n.Equals(settings.CurrentEmployeeName, StringComparison.OrdinalIgnoreCase))
                  ?? EmployeeNames.FirstOrDefault()
                : EmployeeNames.FirstOrDefault();

            if (SelectedEmployee is not null)
                RefreshPreview();
            else
                ParsedEntries = [];
        }
        catch (Exception ex)
        {
            _allShifts = [];
            EmployeeNames = [];
            HasEmployees = false;
            ParsedEntries = [];
            OcrText = string.Empty;
            await Shell.Current.DisplayAlertAsync(_loc.T("import_fail"), ex.Message, _loc.T("ok"));
        }
        finally
        {
            IsBusy = false;
        }
    }

    partial void OnSelectedEmployeeChanged(string? value) => RefreshPreview();

    partial void OnWeekIndexChanged(int value) => RefreshPreview();

    private void RefreshPreview()
    {
        if (string.IsNullOrWhiteSpace(SelectedEmployee) || _allShifts.Count == 0)
        {
            ParsedEntries = [];
            return;
        }

        ParsedEntries = _geminiService.FilterForEmployee(_allShifts, SelectedEmployee);
    }

    [RelayCommand]
    private async Task SaveAsync()
    {
        if (_allShifts.Count == 0 || EmployeeNames.Count == 0)
        {
            await Shell.Current.DisplayAlertAsync(_loc.T("tip"), _loc.T("import_no_shifts"), _loc.T("ok"));
            return;
        }

        var workable = _allShifts.Where(e => !e.IsOff).ToList();
        if (workable.Count == 0)
        {
            await Shell.Current.DisplayAlertAsync(_loc.T("tip"), _loc.T("import_no_shifts"), _loc.T("ok"));
            return;
        }

        try
        {
            IsBusy = true;
            var settings = await _settingsRepository.GetAsync();
            var weekStart = RosterParserService.GetWeekStart(DateTime.Today, WeekIndex == 1);
            var period = WeekIndex == 0 ? _loc.T("this_week") : _loc.T("next_week");

            // Roster with printed dates (may span two weeks): use those dates, ignore the week picker.
            var dated = workable.All(e => e.Date.HasValue);
            var rangeStart = dated ? workable.Min(e => e.Date!.Value) : weekStart;
            var rangeEnd = dated ? workable.Max(e => e.Date!.Value) : weekStart.AddDays(6);
            if (dated)
                period = $" {rangeStart:MM-dd} ~ {rangeEnd:MM-dd} ";

            var employeeNames = EmployeeNames
                .Where(n => !string.IsNullOrWhiteSpace(n))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            var resolvedEmployees = new List<Employee>();
            var existingTotal = 0;
            foreach (var name in employeeNames)
            {
                await _employeeRepository.EnsureExistsAsync(name, settings.DefaultHourlyWage);
                var employee = await _employeeRepository.GetByNameAsync(name);
                if (employee is null) continue;
                resolvedEmployees.Add(employee);
                existingTotal += dated
                    ? (await _shiftRepository.GetByEmployeeRangeAsync(employee.Id, rangeStart, rangeEnd)).Count
                    : (await _shiftRepository.GetByEmployeeWeekAsync(employee.Id, weekStart)).Count;
            }

            if (resolvedEmployees.Count == 0)
            {
                await Shell.Current.DisplayAlertAsync(_loc.T("tip"), _loc.T("import_no_shifts"), _loc.T("ok"));
                return;
            }

            if (existingTotal > 0)
            {
                IsBusy = false;
                var overwrite = await Shell.Current.DisplayAlertAsync(
                    _loc.T("import_overwrite_title"),
                    string.Format(_loc.T("import_overwrite_msg_all"), resolvedEmployees.Count, period, existingTotal),
                    _loc.T("import_overwrite"),
                    _loc.T("cancel"));
                if (!overwrite)
                    return;

                IsBusy = true;
            }

            // Snapshot current settings + DB (same package as Settings → Export) before overwrite.
            await _backupService.CreateAutoBackupAsync();

            var allShifts = new List<Shift>();
            foreach (var employee in resolvedEmployees)
            {
                // Shifts already corrected from a punch card hold the real hours: keep them, and
                // don't add the roster's estimate again on those days.
                if (dated)
                    await _shiftRepository.DeleteRangeAsync(employee.Id, rangeStart, rangeEnd, keepVerified: true);
                else
                    await _shiftRepository.DeleteWeekAsync(employee.Id, weekStart, keepVerified: true);
                var kept = dated
                    ? await _shiftRepository.GetByEmployeeRangeAsync(employee.Id, rangeStart, rangeEnd)
                    : await _shiftRepository.GetByEmployeeWeekAsync(employee.Id, weekStart);
                var verifiedDays = kept.Where(s => s.IsVerified).Select(s => s.Date.Date).ToHashSet();

                var entries = _geminiService.FilterForEmployee(_allShifts, employee.Name);
                allShifts.AddRange(_parserService.ToShifts(entries, employee, weekStart)
                    .Where(s => !verifiedDays.Contains(s.Date.Date)));
            }

            await _shiftRepository.SaveShiftsAsync(allShifts);

            settings = await _settingsRepository.GetAsync();
            if (string.IsNullOrWhiteSpace(settings.CurrentEmployeeName))
            {
                settings.CurrentEmployeeName = resolvedEmployees[0].Name;
                await _settingsRepository.SaveAsync(settings);
            }

            await _reminderService.RescheduleAllAsync();

            await Shell.Current.DisplayAlertAsync(
                _loc.T("saved_ok"),
                string.Format(_loc.T("import_saved_all"), resolvedEmployees.Count, period, allShifts.Count),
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
