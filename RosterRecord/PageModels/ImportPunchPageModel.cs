using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RosterRecord.Data;
using RosterRecord.Models;
using RosterRecord.Services;

namespace RosterRecord.PageModels;

/// <summary>
/// Reads a punch card and replaces the roster's estimated start/end times with the punched ones.
/// </summary>
public partial class ImportPunchPageModel : ObservableObject
{
    private readonly GeminiRosterVisionService _geminiService;
    private readonly EmployeeRepository _employeeRepository;
    private readonly ShiftRepository _shiftRepository;
    private readonly SettingsRepository _settingsRepository;
    private readonly ShiftReminderService _reminderService;
    private readonly RosterBackupService _backupService;
    private readonly AppFormatService _formatService;
    private readonly LocalizationService _loc;
    private readonly ModalErrorHandler _errorHandler;
    private TimecardResult? _card;
    private bool _suppressRefresh;

    [ObservableProperty] private ImageSource? _previewImage;
    [ObservableProperty] private bool _hasImage;
    [ObservableProperty] private bool _hasCard;
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private string _ocrText = string.Empty;
    [ObservableProperty] private List<Employee> _employees = [];
    [ObservableProperty] private Employee? _selectedEmployee;
    [ObservableProperty] private DateTime _periodStart = DateTime.Today.AddDays(-6);
    [ObservableProperty] private string _periodEndText = string.Empty;
    [ObservableProperty] private string _cardInfo = string.Empty;
    [ObservableProperty] private List<PunchMatch> _matches = [];
    [ObservableProperty] private string _summaryText = string.Empty;

    [ObservableProperty] private string _pageTitle = string.Empty;
    [ObservableProperty] private string _hintText = string.Empty;
    [ObservableProperty] private string _pickImageLabel = string.Empty;
    [ObservableProperty] private string _takePhotoLabel = string.Empty;
    [ObservableProperty] private string _employeeLabel = string.Empty;
    [ObservableProperty] private string _periodStartLabel = string.Empty;
    [ObservableProperty] private string _previewLabel = string.Empty;
    [ObservableProperty] private string _saveLabel = string.Empty;
    [ObservableProperty] private string _ocrPlaceholder = string.Empty;

    public ImportPunchPageModel(
        GeminiRosterVisionService geminiService,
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
            _formatService.Apply(settings);
            _loc.SetLanguage(settings.Language);
            ApplyLabels();

            var previous = SelectedEmployee?.Id;
            var list = await _employeeRepository.ListAsync();
            _suppressRefresh = true;
            Employees = list;
            SelectedEmployee = list.FirstOrDefault(e => e.Id == previous)
                               ?? FindEmployee(list, settings.CurrentEmployeeName)
                               ?? list.FirstOrDefault();
            _suppressRefresh = false;
            await RefreshMatchesAsync();
        }
        catch (Exception ex)
        {
            _suppressRefresh = false;
            _errorHandler.HandleError(ex);
        }
    }

    private void ApplyLabels()
    {
        PageTitle = _loc.T("punch_title");
        HintText = _loc.T("punch_hint");
        PickImageLabel = _loc.T("import_pick");
        TakePhotoLabel = _loc.T("import_camera");
        EmployeeLabel = _loc.T("import_pick_employee");
        PeriodStartLabel = _loc.T("punch_period_start");
        PreviewLabel = _loc.T("import_preview");
        SaveLabel = _loc.T("punch_save");
        OcrPlaceholder = _loc.T("import_ocr_placeholder");
    }

    private static Employee? FindEmployee(IEnumerable<Employee> list, string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
            return null;
        var key = name.Trim();
        return list.FirstOrDefault(e => e.Name.Equals(key, StringComparison.OrdinalIgnoreCase))
               ?? list.FirstOrDefault(e => e.Name.Contains(key, StringComparison.OrdinalIgnoreCase) ||
                                           key.Contains(e.Name, StringComparison.OrdinalIgnoreCase));
    }

    [RelayCommand]
    private async Task PickImageAsync()
    {
        try
        {
            var result = await FilePicker.Default.PickAsync(new PickOptions
            {
                PickerTitle = _loc.T("punch_pick_title"),
                FileTypes = FilePickerFileType.Images
            });
            if (result is not null)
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
            if (photo is not null)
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
            _card = null;
            HasCard = false;
            Matches = [];
            SummaryText = CardInfo = OcrText = string.Empty;

            var settings = await _settingsRepository.GetAsync();
            if (string.IsNullOrWhiteSpace(settings.GeminiApiKey))
            {
                await Shell.Current.DisplayAlertAsync(_loc.T("import_need_key_title"), _loc.T("import_need_key"), _loc.T("ok"));
                return;
            }

            var card = await _geminiService.RecognizeTimecardAsync(bytes, settings.GeminiApiKey, settings.GeminiModel);
            _card = card;
            OcrText = card.RawText;
            HasCard = true;

            _suppressRefresh = true;
            SelectedEmployee = FindEmployee(Employees, card.CardName) ?? SelectedEmployee;
            PeriodStart = card.PeriodStart ?? GuessPeriodStart(card.Punches);
            _suppressRefresh = false;

            CardInfo = string.Format(
                _loc.T("punch_card_info"),
                string.IsNullOrWhiteSpace(card.CardName) ? "?" : card.CardName,
                card.Punches.Count,
                card.PeriodStart is null ? _loc.T("punch_period_unread") : string.Empty);

            await RefreshMatchesAsync();
        }
        catch (Exception ex)
        {
            _suppressRefresh = false;
            await Shell.Current.DisplayAlertAsync(_loc.T("import_fail"), ex.Message, _loc.T("ok"));
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>
    /// Fallback when the handwritten period is unreadable: the most recent 7-day window ending today
    /// that starts on the first punched weekday.
    /// </summary>
    private static DateTime GuessPeriodStart(IReadOnlyList<PunchRecord> punches)
    {
        var today = DateTime.Today;
        if (punches.Count == 0)
            return today.AddDays(-6);
        var first = punches[0].Day;
        var start = today.AddDays(-6);
        while (start.DayOfWeek != first)
            start = start.AddDays(1);
        return start;
    }

    partial void OnSelectedEmployeeChanged(Employee? value)
    {
        if (!_suppressRefresh)
            _ = RefreshMatchesAsync();
    }

    partial void OnPeriodStartChanged(DateTime value)
    {
        PeriodEndText = $"~ {_formatService.FormatDate(value.Date.AddDays(6))}";
        if (!_suppressRefresh)
            _ = RefreshMatchesAsync();
    }

    private async Task RefreshMatchesAsync()
    {
        PeriodEndText = $"~ {_formatService.FormatDate(PeriodStart.Date.AddDays(6))}";
        if (_card is null || SelectedEmployee is null)
        {
            Matches = [];
            SummaryText = string.Empty;
            return;
        }

        try
        {
            var start = PeriodStart.Date;
            var shifts = await _shiftRepository.GetByEmployeeRangeAsync(SelectedEmployee.Id, start, start.AddDays(6));
            var matches = PunchMatcher.Match(start, _card.Punches, shifts);
            foreach (var m in matches)
                Describe(m);
            Matches = matches;

            var updates = matches.Count(m => m.Kind == PunchMatchKind.Update);
            var added = matches.Count(m => m.Kind == PunchMatchKind.New);
            var noPunch = matches.Count(m => m.Kind == PunchMatchKind.NoPunch);
            SummaryText = string.Format(_loc.T("punch_summary"), updates, added, noPunch);
        }
        catch (Exception ex)
        {
            _errorHandler.HandleError(ex);
        }
    }

    private void Describe(PunchMatch m)
    {
        m.DayDisplay = $"{m.Date:MM-dd} {_formatService.FormatWeekday(m.Date)}";
        var punched = m.Punch is null ? string.Empty : _formatService.FormatTimeRange(m.Punch.In, m.Punch.Out);
        var roster = m.Shift is null ? string.Empty : _formatService.FormatTimeRange(m.Shift.StartTime, m.Shift.EndTime);
        var est = m.Shift is { IsEstimated: true } ? $" {_loc.T("estimate_mark")}" : string.Empty;

        (m.Description, m.TextColor) = m.Kind switch
        {
            PunchMatchKind.Update => ($"{roster}{est} → {punched}", Color.FromArgb("#2563EB")),
            PunchMatchKind.Unchanged => ($"{punched} ✓", Colors.Gray),
            PunchMatchKind.New => ($"{_loc.T("punch_new")} {punched}", Color.FromArgb("#16A34A")),
            _ => ($"{roster}{est}  {_loc.T("punch_no_punch")}", Color.FromArgb("#D97706")),
        };

        if (m.DayCorrected)
            m.Description += $"  {_loc.T("punch_day_fixed")}";
        if (m.Punch is { TotalMismatch: true })
            m.Description += $"  {_loc.T("punch_check_total")}";
    }

    [RelayCommand]
    private async Task SaveAsync()
    {
        if (_card is null || SelectedEmployee is null)
        {
            await Shell.Current.DisplayAlertAsync(_loc.T("tip"), _loc.T("punch_none"), _loc.T("ok"));
            return;
        }

        var toApply = Matches.Where(m => m.Kind is PunchMatchKind.Update or PunchMatchKind.New).ToList();
        if (toApply.Count == 0)
        {
            await Shell.Current.DisplayAlertAsync(_loc.T("tip"), _loc.T("punch_nothing"), _loc.T("ok"));
            return;
        }

        try
        {
            IsBusy = true;
            await _backupService.CreateAutoBackupAsync();

            foreach (var m in toApply)
            {
                var punch = m.Punch!;
                var shift = m.Shift ?? new Shift
                {
                    EmployeeId = SelectedEmployee.Id,
                    EmployeeName = SelectedEmployee.Name,
                    Date = m.Date,
                    WeekStart = RosterParserService.GetWeekStart(m.Date, false)
                };
                shift.StartTime = punch.In;
                shift.EndTime = punch.Out;
                shift.PaidHours = 0; // derive from the real times now
                shift.IsVerified = true;
                await _shiftRepository.UpsertAsync(shift);
            }

            await _reminderService.RescheduleAllAsync();
            await Shell.Current.DisplayAlertAsync(
                _loc.T("saved_ok"),
                string.Format(_loc.T("punch_saved"),
                    toApply.Count(m => m.Kind == PunchMatchKind.Update),
                    toApply.Count(m => m.Kind == PunchMatchKind.New)),
                _loc.T("ok"));
            await RefreshMatchesAsync();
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
