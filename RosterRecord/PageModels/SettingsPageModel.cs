using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RosterRecord.Data;
using RosterRecord.Models;
using RosterRecord.Services;

namespace RosterRecord.PageModels;

public partial class TelegramBotItem : ObservableObject
{
    [ObservableProperty]
    private bool _isEnabled = true;

    [ObservableProperty]
    private string _botToken = string.Empty;

    [ObservableProperty]
    private string _chatId = string.Empty;

    [ObservableProperty]
    private string _label = string.Empty;

    public TelegramBotConfig ToConfig() => new()
    {
        IsEnabled = IsEnabled,
        BotToken = BotToken.Trim(),
        ChatId = ChatId.Trim(),
        Label = string.IsNullOrWhiteSpace(Label) ? null : Label.Trim()
    };

    public static TelegramBotItem FromConfig(TelegramBotConfig config) => new()
    {
        IsEnabled = config.IsEnabled,
        BotToken = config.BotToken,
        ChatId = config.ChatId,
        Label = config.Label ?? string.Empty
    };
}

public partial class ReminderRuleItem : ObservableObject
{
    [ObservableProperty]
    private ReminderRuleType _type;

    [ObservableProperty]
    private TimeSpan _timeOfDay = new(20, 0, 0);

    [ObservableProperty]
    private int _minutesBefore = 60;

    [ObservableProperty]
    private string _summary = string.Empty;

    [ObservableProperty]
    private bool _isDayBefore;

    [ObservableProperty]
    private bool _isBeforeStart;

    public void Refresh(LocalizationService loc, AppFormatService format)
    {
        IsDayBefore = Type == ReminderRuleType.DayBeforeAtTime;
        IsBeforeStart = Type == ReminderRuleType.MinutesBeforeStart;
        Summary = Type == ReminderRuleType.DayBeforeAtTime
            ? string.Format(loc.T("reminder_summary_day_before"), format.FormatTime(TimeOfDay))
            : string.Format(loc.T("reminder_summary_before_start"), MinutesBefore);
    }

    public ReminderRule ToRule() => new()
    {
        Type = Type,
        TimeOfDay = TimeOfDay,
        MinutesBefore = Math.Max(1, MinutesBefore)
    };
}

public partial class UnpaidBreakRuleItem : ObservableObject
{
    [ObservableProperty]
    private BreakCompareOperator _operator = BreakCompareOperator.GreaterThan;

    [ObservableProperty]
    private double _afterHours = 5;

    [ObservableProperty]
    private int _breakMinutes = 30;

    [ObservableProperty]
    private string _summary = string.Empty;

    public void Refresh(LocalizationService loc)
    {
        var op = Operator == BreakCompareOperator.GreaterThanOrEqual ? ">=" : ">";
        Summary = string.Format(loc.T("unpaid_break_summary"), op, AfterHours.ToString("0.##"), BreakMinutes);
    }

    public UnpaidBreakRule ToRule() => new()
    {
        Operator = Operator,
        AfterHours = Math.Max(0, AfterHours),
        BreakMinutes = Math.Max(0, BreakMinutes)
    };
}

public partial class PublicHolidayItem : ObservableObject
{
    [ObservableProperty]
    private DateTime _date = DateTime.Today;

    [ObservableProperty]
    private string _name = string.Empty;

    [ObservableProperty]
    private string _summary = string.Empty;

    public void Refresh(AppFormatService format) =>
        Summary = $"{format.FormatDate(Date)}  {Name}";

    public PublicHoliday ToHoliday(string regionCode) => new()
    {
        Date = Date.Date,
        Name = Name.Trim(),
        RegionCode = regionCode
    };
}

public sealed class SettingsMenuItem
{
    public SettingsMenuItem(string section, string title, string subtitle)
    {
        Section = section;
        Title = title;
        Subtitle = subtitle;
    }

    public string Section { get; }
    public string Title { get; }
    public string Subtitle { get; }
}

public partial class SettingsPageModel : ObservableObject
{
    private readonly SettingsRepository _settingsRepository;
    private readonly EmployeeRepository _employeeRepository;
    private readonly ShiftReminderService _reminderService;
    private readonly TelegramNotificationService _telegramService;
    private readonly ReminderRelayService _relayService;
    private readonly RosterBackupService _backupService;
    private readonly AppFormatService _formatService;
    private readonly LocalizationService _loc;
    private readonly ModalErrorHandler _errorHandler;

    public LocalizationService Loc => _loc;

    public List<string> DateFormatOptions { get; } =
    [
        "yyyy-MM-dd",
        "dd/MM/yyyy",
        "MM/dd/yyyy",
        "yyyy年M月d日"
    ];

    public List<string> TimeFormatOptions { get; } =
    [
        "HH:mm",
        "h:mm tt"
    ];

    public List<string> LanguageOptions { get; } =
    [
        "简体中文",
        "English"
    ];

    public List<string> ReminderTypeOptions { get; private set; } = [];

    /// <summary>Index 0 = Monday … 6 = Sunday.</summary>
    public List<string> WeekStartOptions => _loc.IsChinese
        ? new List<string> { "周一", "周二", "周三", "周四", "周五", "周六", "周日" }
        : new List<string> { "Monday", "Tuesday", "Wednesday", "Thursday", "Friday", "Saturday", "Sunday" };

    [ObservableProperty]
    private int _selectedWeekStartIndex;

    public List<string> BreakCompareOptions { get; private set; } = [];

    [ObservableProperty]
    private decimal _defaultHourlyWage = 34.76m;

    [ObservableProperty]
    private string _defaultHourlyWageText = "34.76";

    [ObservableProperty]
    private string _saturdayHourlyWageText = "41.72";

    [ObservableProperty]
    private string _sundayHourlyWageText = "48.67";

    [ObservableProperty]
    private string _holidayHourlyWageText = "50";

    [ObservableProperty]
    private ObservableCollection<UnpaidBreakRuleItem> _unpaidBreakRules = [];

    [ObservableProperty]
    private string? _selectedBreakCompareOption;

    [ObservableProperty]
    private string _newBreakAfterHoursText = "5";

    [ObservableProperty]
    private string _newBreakMinutesText = "30";

    [ObservableProperty]
    private string _selectedDateFormat = "yyyy-MM-dd";

    [ObservableProperty]
    private string _selectedTimeFormat = "HH:mm";

    [ObservableProperty]
    private string _selectedLanguageOption = "简体中文";

    [ObservableProperty]
    private bool _reminderEnabled = true;

    [ObservableProperty]
    private bool _telegramReminderEnabled;

    [ObservableProperty]
    private ObservableCollection<TelegramBotItem> _telegramBots = [];

    [ObservableProperty]
    private string _newTelegramBotToken = string.Empty;

    [ObservableProperty]
    private string _newTelegramChatId = string.Empty;

    [ObservableProperty]
    private string _newTelegramBotLabel = string.Empty;

    [ObservableProperty]
    private string _relayUrl = string.Empty;

    [ObservableProperty]
    private string _relayToken = string.Empty;

    [ObservableProperty]
    private ObservableCollection<ReminderRuleItem> _reminderRules = [];

    [ObservableProperty]
    private string? _selectedReminderTypeOption;

    [ObservableProperty]
    private TimeSpan _newReminderTime = new(20, 0, 0);

    [ObservableProperty]
    private string _newReminderMinutesText = "60";

    [ObservableProperty]
    private bool _isNewReminderDayBefore = true;

    [ObservableProperty]
    private string _reminderScheduleHint = string.Empty;

    private bool _loadingSettings;

    [ObservableProperty]
    private List<string> _employeeNames = [];

    [ObservableProperty]
    private string? _selectedEmployeeName;

    [ObservableProperty]
    private string _geminiApiKey = string.Empty;

    [ObservableProperty]
    private string _geminiModel = GeminiRosterVisionService.DefaultModelId;

    [ObservableProperty]
    private bool _isBusy;

    [ObservableProperty]
    private string _formatPreview = string.Empty;

    [ObservableProperty]
    private List<string> _holidayRegionOptions = [];

    [ObservableProperty]
    private string? _selectedHolidayRegionOption;

    [ObservableProperty]
    private ObservableCollection<PublicHolidayItem> _publicHolidays = [];

    [ObservableProperty]
    private DateTime _newHolidayDate = DateTime.Today;

    [ObservableProperty]
    private string _newHolidayName = string.Empty;

    [ObservableProperty]
    private string _holidayImportYearText = "";

    [ObservableProperty]
    private List<SettingsMenuItem> _menuItems = [];

    public SettingsPageModel(
        SettingsRepository settingsRepository,
        EmployeeRepository employeeRepository,
        ShiftReminderService reminderService,
        TelegramNotificationService telegramService,
        ReminderRelayService relayService,
        RosterBackupService backupService,
        AppFormatService formatService,
        LocalizationService loc,
        ModalErrorHandler errorHandler)
    {
        _settingsRepository = settingsRepository;
        _employeeRepository = employeeRepository;
        _reminderService = reminderService;
        _telegramService = telegramService;
        _relayService = relayService;
        _backupService = backupService;
        _formatService = formatService;
        _loc = loc;
        _errorHandler = errorHandler;
    }

    public void RefreshMenu()
    {
        MenuItems =
        [
            new SettingsMenuItem("preferences", _loc.T("settings_cat_preferences"), _loc.T("settings_cat_preferences_desc")),
            new SettingsMenuItem("wages", _loc.T("settings_cat_wages"), _loc.T("settings_cat_wages_desc")),
            new SettingsMenuItem("calendar", _loc.T("settings_cat_calendar"), _loc.T("settings_cat_calendar_desc")),
            new SettingsMenuItem("reminders", _loc.T("settings_cat_reminders"), _loc.T("settings_cat_reminders_desc")),
            new SettingsMenuItem("backup", _loc.T("settings_cat_backup"), _loc.T("settings_cat_backup_desc")),
            new SettingsMenuItem("api", _loc.T("settings_cat_api"), _loc.T("settings_cat_api_desc")),
        ];
        NotifyLoc();
    }

    [RelayCommand]
    private Task OpenSectionAsync(string? section)
    {
        if (string.IsNullOrWhiteSpace(section))
            return Task.CompletedTask;

        return Shell.Current.GoToAsync($"settings-{section}");
    }

    public async Task LoadAsync()
    {
        try
        {
            _loadingSettings = true;
            var settings = await _settingsRepository.GetAsync();
            _formatService.Apply(settings);
            _loc.SetLanguage(settings.Language);
            RefreshReminderTypeOptions();
            RefreshBreakCompareOptions();
            RefreshMenu();
            NotifyLoc();

            DefaultHourlyWage = settings.DefaultHourlyWage;
            DefaultHourlyWageText = settings.DefaultHourlyWage.ToString("0.##");
            SaturdayHourlyWageText = settings.SaturdayHourlyWage.ToString("0.##");
            SundayHourlyWageText = settings.SundayHourlyWage.ToString("0.##");
            HolidayHourlyWageText = settings.HolidayHourlyWage.ToString("0.##");
            UnpaidBreakRules = new ObservableCollection<UnpaidBreakRuleItem>(
                settings.UnpaidBreakRules
                    .OrderBy(r => r.AfterHours)
                    .Select(ToBreakItem));
            RefreshAllBreakSummaries();
            SelectedBreakCompareOption = BreakCompareOptions.FirstOrDefault();
            NewBreakAfterHoursText = "5";
            NewBreakMinutesText = "30";
            SelectedDateFormat = DateFormatOptions.Contains(settings.DateFormat)
                ? settings.DateFormat
                : DateFormatOptions[0];
            SelectedTimeFormat = TimeFormatOptions.Contains(settings.TimeFormat)
                ? settings.TimeFormat
                : TimeFormatOptions[0];
            SelectedWeekStartIndex = ((int)settings.FirstDayOfWeek + 6) % 7;
            SelectedLanguageOption = settings.Language.StartsWith("zh", StringComparison.OrdinalIgnoreCase)
                ? "简体中文"
                : "English";

            ReminderEnabled = settings.ReminderEnabled;
            TelegramReminderEnabled = settings.TelegramReminderEnabled;
            TelegramBots = new ObservableCollection<TelegramBotItem>(
                settings.TelegramBots.Select(TelegramBotItem.FromConfig));
            RelayUrl = settings.RelayUrl ?? string.Empty;
            RelayToken = settings.RelayToken ?? string.Empty;
            ReminderRules = new ObservableCollection<ReminderRuleItem>(
                settings.ReminderRules.Select(ToItem));
            RefreshAllRuleSummaries();

            SelectedReminderTypeOption = ReminderTypeOptions.FirstOrDefault();
            RefreshHolidayRegionOptions();
            SelectedHolidayRegionOption = HolidayRegionOptions.FirstOrDefault(o =>
                o.Contains(settings.HolidayRegionCode, StringComparison.OrdinalIgnoreCase))
                ?? HolidayRegionOptions.FirstOrDefault();
            PublicHolidays = new ObservableCollection<PublicHolidayItem>(
                settings.PublicHolidays.OrderBy(h => h.Date).Select(h =>
                {
                    var item = new PublicHolidayItem { Date = h.Date, Name = h.Name };
                    item.Refresh(_formatService);
                    return item;
                }));
            HolidayImportYearText = DateTime.Today.Year.ToString();

            GeminiApiKey = settings.GeminiApiKey ?? string.Empty;
            GeminiModel = string.IsNullOrWhiteSpace(settings.GeminiModel)
                ? GeminiRosterVisionService.DefaultModelId
                : settings.GeminiModel;

            var employees = await _employeeRepository.ListAsync();
            var names = employees.Select(e => e.Name).ToList();
            EmployeeNames = names;

            string? selected = null;
            if (!string.IsNullOrWhiteSpace(settings.CurrentEmployeeName))
            {
                selected = names.FirstOrDefault(n =>
                    n.Equals(settings.CurrentEmployeeName, StringComparison.OrdinalIgnoreCase));
            }

            if (selected is null && names.Count == 1)
                selected = names[0];

            SelectedEmployeeName = selected;
            RefreshPreview();
        }
        catch (Exception ex)
        {
            _errorHandler.HandleError(ex);
        }
        finally
        {
            _loadingSettings = false;
        }
    }

    partial void OnReminderEnabledChanged(bool value)
    {
        if (_loadingSettings)
            return;

        _ = PersistReminderSettingsAsync();
    }

    partial void OnSelectedDateFormatChanged(string value) => RefreshPreview();
    partial void OnSelectedTimeFormatChanged(string value) => RefreshPreview();

    partial void OnSelectedReminderTypeOptionChanged(string? value)
    {
        IsNewReminderDayBefore = ReminderTypeOptions.Count == 0 ||
                                 string.Equals(value, ReminderTypeOptions[0], StringComparison.Ordinal);
    }

    private void RefreshPreview()
    {
        try
        {
            var date = DateTime.Today.ToString(SelectedDateFormat);
            var time = DateTime.Today.AddHours(9).AddMinutes(30).ToString(SelectedTimeFormat);
            FormatPreview = $"{date}  ·  {time}";
        }
        catch
        {
            FormatPreview = string.Empty;
        }
    }

    private void RefreshReminderTypeOptions()
    {
        ReminderTypeOptions =
        [
            _loc.T("reminder_type_day_before"),
            _loc.T("reminder_type_before_start")
        ];
        OnPropertyChanged(nameof(ReminderTypeOptions));
        SelectedReminderTypeOption = ReminderTypeOptions[0];
        IsNewReminderDayBefore = true;
    }

    private void RefreshBreakCompareOptions()
    {
        BreakCompareOptions =
        [
            _loc.T("break_op_gt"),
            _loc.T("break_op_gte")
        ];
        OnPropertyChanged(nameof(BreakCompareOptions));
        SelectedBreakCompareOption = BreakCompareOptions.FirstOrDefault();
    }

    private void RefreshAllRuleSummaries()
    {
        foreach (var item in ReminderRules)
            item.Refresh(_loc, _formatService);
    }

    private void RefreshAllBreakSummaries()
    {
        foreach (var item in UnpaidBreakRules)
            item.Refresh(_loc);
    }

    private ReminderRuleItem ToItem(ReminderRule rule)
    {
        var item = new ReminderRuleItem
        {
            Type = rule.Type,
            TimeOfDay = rule.TimeOfDay,
            MinutesBefore = rule.MinutesBefore <= 0 ? 60 : rule.MinutesBefore
        };
        item.Refresh(_loc, _formatService);
        return item;
    }

    private UnpaidBreakRuleItem ToBreakItem(UnpaidBreakRule rule)
    {
        var item = new UnpaidBreakRuleItem
        {
            Operator = rule.Operator,
            AfterHours = rule.AfterHours,
            BreakMinutes = rule.BreakMinutes
        };
        item.Refresh(_loc);
        return item;
    }

    private void RefreshHolidayRegionOptions()
    {
        HolidayRegionOptions = HolidayImportService.Regions
            .Select(r => $"{r.Display(_loc.IsChinese)} [{r.Code}]")
            .ToList();
        OnPropertyChanged(nameof(HolidayRegionOptions));
    }

    private string ResolveSelectedRegionCode(string? fallback)
    {
        var selected = SelectedHolidayRegionOption ?? string.Empty;
        var match = HolidayImportService.Regions.FirstOrDefault(r =>
            selected.Contains($"[{r.Code}]", StringComparison.OrdinalIgnoreCase));
        return match?.Code ?? fallback ?? "AU-NT";
    }

    private void NotifyLoc()
    {
        OnPropertyChanged(nameof(Loc));
        var index = SelectedWeekStartIndex;
        OnPropertyChanged(nameof(WeekStartOptions));
        SelectedWeekStartIndex = index;
    }

    [RelayCommand]
    private async Task ExportBackupAsync()
    {
        try
        {
            IsBusy = true;
            await using var stream = new MemoryStream();
            await _backupService.ExportAsync(stream);
            stream.Position = 0;

            var result = await CommunityToolkit.Maui.Storage.FileSaver.Default.SaveAsync(
                RosterBackupService.CreateExportFileName(),
                stream);

            if (result.IsSuccessful)
            {
                await Shell.Current.DisplayAlertAsync(
                    _loc.T("saved_ok"),
                    _loc.T("backup_export_ok"),
                    "OK");
            }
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
    private async Task ImportBackupAsync()
    {
        try
        {
            var pick = await FilePicker.Default.PickAsync(new PickOptions
            {
                PickerTitle = _loc.T("backup_import_pick"),
                FileTypes = RosterFileTypes.Backup
            });

            if (pick is null)
                return;

            var confirm = await Shell.Current.DisplayAlertAsync(
                _loc.T("backup_import_title"),
                _loc.T("backup_import_confirm"),
                _loc.T("backup_import_overwrite"),
                _loc.T("cancel"));

            if (!confirm)
                return;

            IsBusy = true;

            await using var stream = await pick.OpenReadAsync();
            await _backupService.ImportAsync(stream);

            var settings = await _settingsRepository.GetAsync();
            _formatService.Apply(settings);
            _loc.SetLanguage(settings.Language);
            RefreshMenu();
            NotifyLoc();

            await _reminderService.RescheduleAllAsync();

            await Shell.Current.DisplayAlertAsync(
                _loc.T("saved_ok"),
                _loc.T("backup_import_ok"),
                "OK");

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

    [RelayCommand]
    private async Task AddTelegramBotAsync()
    {
        if (string.IsNullOrWhiteSpace(NewTelegramBotToken) || string.IsNullOrWhiteSpace(NewTelegramChatId))
        {
            await Shell.Current.DisplayAlertAsync(_loc.T("tip"), _loc.T("telegram_add_need_fields"), "OK");
            return;
        }

        TelegramBots.Add(new TelegramBotItem
        {
            IsEnabled = true,
            BotToken = NewTelegramBotToken.Trim(),
            ChatId = NewTelegramChatId.Trim(),
            Label = NewTelegramBotLabel.Trim()
        });

        NewTelegramBotToken = string.Empty;
        NewTelegramChatId = string.Empty;
        NewTelegramBotLabel = string.Empty;
    }

    [RelayCommand]
    private void RemoveTelegramBot(TelegramBotItem? item)
    {
        if (item is null) return;
        TelegramBots.Remove(item);
    }

    [RelayCommand]
    private async Task TestRelayAsync()
    {
        if (string.IsNullOrWhiteSpace(RelayUrl) || string.IsNullOrWhiteSpace(RelayToken))
        {
            await Shell.Current.DisplayAlertAsync(_loc.T("tip"), _loc.T("relay_test_need"), "OK");
            return;
        }

        IsBusy = true;
        string? error;
        try
        {
            error = await _relayService.TestAsync(RelayUrl, RelayToken);
        }
        finally
        {
            IsBusy = false;
        }

        if (error is null)
            await Shell.Current.DisplayAlertAsync(_loc.T("saved_ok"), _loc.T("relay_test_ok"), "OK");
        else if (error == "401")
            await Shell.Current.DisplayAlertAsync(_loc.T("tip"), _loc.T("relay_test_bad_token"), "OK");
        else
            await Shell.Current.DisplayAlertAsync(_loc.T("tip"), string.Format(_loc.T("relay_test_fail"), error), "OK");
    }

    [RelayCommand]
    private async Task TestTelegramAsync()
    {
        try
        {
            var bots = TelegramBots.Select(b => b.ToConfig()).ToList();
            var activeBots = bots
                .Where(b => b.IsEnabled &&
                            !string.IsNullOrWhiteSpace(b.BotToken) &&
                            !string.IsNullOrWhiteSpace(b.ChatId))
                .ToList();

            if (activeBots.Count == 0)
            {
                await Shell.Current.DisplayAlertAsync(_loc.T("tip"), _loc.T("telegram_test_need_enable"), "OK");
                return;
            }

            var result = await _telegramService.SendReminderAsync(
                _loc.T("telegram_test_title"),
                _loc.T("telegram_test_body"),
                true,
                activeBots);

            if (result.AllSucceeded)
            {
                await Shell.Current.DisplayAlertAsync(_loc.T("saved_ok"), _loc.T("telegram_test_sent"), "OK");
                return;
            }

            var detail = result.Errors.Count > 0
                ? string.Join("\n", result.Errors)
                : _loc.T("telegram_test_need_enable");
            await Shell.Current.DisplayAlertAsync(
                _loc.T("tip"),
                string.Format(_loc.T("telegram_test_fail"), detail),
                "OK");
        }
        catch (Exception ex)
        {
            _errorHandler.HandleError(ex);
        }
    }

    private async Task PersistReminderSettingsAsync()
    {
        try
        {
            var settings = await _settingsRepository.GetAsync();
            var rules = ReminderRules.Select(r => r.ToRule()).ToList();
            if (rules.Count == 0)
            {
                rules.Add(new ReminderRule
                {
                    Type = ReminderRuleType.DayBeforeAtTime,
                    TimeOfDay = new TimeSpan(20, 0, 0)
                });
            }

            settings.ReminderEnabled = ReminderEnabled;
            settings.ReminderRules = rules;
            settings.ReminderTime = rules.FirstOrDefault(r => r.Type == ReminderRuleType.DayBeforeAtTime)?.TimeOfDay
                                    ?? settings.ReminderTime;
            await _settingsRepository.SaveAsync(settings);

            if (ReminderEnabled)
                await ShiftReminderService.RequestPermissionIfNeededAsync();

            var schedule = await _reminderService.RescheduleAllAsync();
            ReminderScheduleHint = FormatReminderScheduleHint(schedule);
        }
        catch (Exception ex)
        {
            _errorHandler.HandleError(ex);
        }
    }

    public async Task RefreshReminderScheduleHintAsync()
    {
        try
        {
            var schedule = await _reminderService.RescheduleAllAsync();
            ReminderScheduleHint = FormatReminderScheduleHint(schedule);
        }
        catch (Exception ex)
        {
            _errorHandler.HandleError(ex);
        }
    }

    private string FormatReminderScheduleHint(ReminderScheduleResult result)
    {
        if (!ReminderEnabled)
            return string.Empty;

        if (result.ScheduledCount <= 0 || result.NextNotifyAt is null)
            return _loc.T("reminder_none_scheduled");

        var when = result.NextNotifyAt.Value.LocalDateTime;
        var whenText = $"{_formatService.FormatDate(when)} {_formatService.FormatTime(when.TimeOfDay)}";
        return string.Format(_loc.T("reminder_schedule_hint"), result.ScheduledCount, whenText);
    }

    [RelayCommand]
    private async Task AddReminderAsync()
    {
        var isDayBefore = IsNewReminderDayBefore;
        if (!int.TryParse(NewReminderMinutesText, out var minutes) || minutes < 1)
            minutes = 60;

        var item = new ReminderRuleItem
        {
            Type = isDayBefore ? ReminderRuleType.DayBeforeAtTime : ReminderRuleType.MinutesBeforeStart,
            TimeOfDay = NewReminderTime,
            MinutesBefore = minutes
        };
        item.Refresh(_loc, _formatService);
        ReminderRules.Add(item);
        await PersistReminderSettingsAsync();
    }

    [RelayCommand]
    private async Task RemoveReminderAsync(ReminderRuleItem? item)
    {
        if (item is null) return;
        ReminderRules.Remove(item);
        await PersistReminderSettingsAsync();
    }

    [RelayCommand]
    private void AddUnpaidBreak()
    {
        if (!double.TryParse(NewBreakAfterHoursText, out var hours) || hours < 0)
            hours = 5;
        if (!int.TryParse(NewBreakMinutesText, out var minutes) || minutes < 0)
            minutes = 30;

        var isGte = BreakCompareOptions.Count > 1 &&
                    string.Equals(SelectedBreakCompareOption, BreakCompareOptions[1], StringComparison.Ordinal);

        var item = new UnpaidBreakRuleItem
        {
            Operator = isGte ? BreakCompareOperator.GreaterThanOrEqual : BreakCompareOperator.GreaterThan,
            AfterHours = hours,
            BreakMinutes = minutes
        };
        item.Refresh(_loc);
        UnpaidBreakRules.Add(item);
        UnpaidBreakRules = new ObservableCollection<UnpaidBreakRuleItem>(
            UnpaidBreakRules.OrderBy(r => r.AfterHours).ThenBy(r => r.BreakMinutes));
    }

    [RelayCommand]
    private void RemoveUnpaidBreak(UnpaidBreakRuleItem? item)
    {
        if (item is null) return;
        UnpaidBreakRules.Remove(item);
    }

    [RelayCommand]
    private async Task ImportHolidaysAsync()
    {
        try
        {
            if (!int.TryParse(HolidayImportYearText, out var year) || year < 2000 || year > 2100)
                year = DateTime.Today.Year;

            var region = ResolveSelectedRegionCode("AU-NT");
            var imported = HolidayImportService.Import(region, year);
            var existing = PublicHolidays.Select(h => h.ToHoliday(region));
            var merged = HolidayImportService.Merge(existing, imported);

            PublicHolidays = new ObservableCollection<PublicHolidayItem>(
                merged.Select(h =>
                {
                    var item = new PublicHolidayItem { Date = h.Date, Name = h.Name };
                    item.Refresh(_formatService);
                    return item;
                }));

            // Persist immediately so salary calculations update right away.
            await PersistHolidaysOnlyAsync(region);
            await Shell.Current.DisplayAlertAsync(
                _loc.T("saved_ok"),
                _loc.T("holiday_imported_msg"),
                "OK");
        }
        catch (Exception ex)
        {
            _errorHandler.HandleError(ex);
        }
    }

    [RelayCommand]
    private async Task AddHolidayAsync()
    {
        if (string.IsNullOrWhiteSpace(NewHolidayName))
        {
            await Shell.Current.DisplayAlertAsync(_loc.T("saved_ok"), _loc.T("holiday_name_required"), "OK");
            return;
        }

        var region = ResolveSelectedRegionCode("AU-NT");
        var item = new PublicHolidayItem
        {
            Date = NewHolidayDate.Date,
            Name = NewHolidayName.Trim()
        };
        item.Refresh(_formatService);

        var existing = PublicHolidays.FirstOrDefault(h => h.Date.Date == item.Date.Date);
        if (existing is not null)
            PublicHolidays.Remove(existing);
        PublicHolidays.Add(item);
        PublicHolidays = new ObservableCollection<PublicHolidayItem>(
            PublicHolidays.OrderBy(h => h.Date));

        await PersistHolidaysOnlyAsync(region);
        NewHolidayName = string.Empty;
    }

    [RelayCommand]
    private async Task RemoveHolidayAsync(PublicHolidayItem? item)
    {
        if (item is null) return;
        PublicHolidays.Remove(item);
        await PersistHolidaysOnlyAsync(ResolveSelectedRegionCode("AU-NT"));
    }

    private async Task PersistHolidaysOnlyAsync(string regionCode)
    {
        var settings = await _settingsRepository.GetAsync();
        settings.HolidayRegionCode = regionCode;
        settings.PublicHolidays = PublicHolidays
            .Select(h => h.ToHoliday(regionCode))
            .OrderBy(h => h.Date)
            .ToList();
        await _settingsRepository.SaveAsync(settings);
        _formatService.Apply(settings);
    }

    [RelayCommand]
    private async Task SaveAsync()
    {
        try
        {
            IsBusy = true;
            var existing = await _settingsRepository.GetAsync();

            decimal ParseWage(string text, decimal fallback) =>
                decimal.TryParse(text, out var value) ? value : fallback;

            var wage = ParseWage(DefaultHourlyWageText, existing.DefaultHourlyWage);
            var sat = ParseWage(SaturdayHourlyWageText, existing.SaturdayHourlyWage);
            var sun = ParseWage(SundayHourlyWageText, existing.SundayHourlyWage);
            var holiday = ParseWage(HolidayHourlyWageText, existing.HolidayHourlyWage);
            DefaultHourlyWage = wage;

            if (!string.IsNullOrWhiteSpace(SelectedEmployeeName))
            {
                var employee = await _employeeRepository.GetByNameAsync(SelectedEmployeeName);
                if (employee is not null)
                {
                    employee.HourlyWage = wage;
                    await _employeeRepository.SaveAsync(employee);
                }
            }

            var currentName = !string.IsNullOrWhiteSpace(SelectedEmployeeName)
                ? SelectedEmployeeName.Trim()
                : existing.CurrentEmployeeName;

            var language = SelectedLanguageOption == "English" ? "en" : "zh-CN";
            var rules = ReminderRules.Select(r => r.ToRule()).ToList();
            if (rules.Count == 0)
            {
                rules.Add(new ReminderRule
                {
                    Type = ReminderRuleType.DayBeforeAtTime,
                    TimeOfDay = new TimeSpan(20, 0, 0)
                });
            }

            var region = ResolveSelectedRegionCode(existing.HolidayRegionCode);
            var settings = new AppSettings
            {
                DefaultHourlyWage = wage,
                SaturdayHourlyWage = sat,
                SundayHourlyWage = sun,
                HolidayHourlyWage = holiday,
                UnpaidBreakRules = UnpaidBreakRules
                    .Select(r => r.ToRule())
                    .OrderBy(r => r.AfterHours)
                    .ToList(),
                DateFormat = SelectedDateFormat,
                TimeFormat = SelectedTimeFormat,
                Language = language,
                FirstDayOfWeek = (DayOfWeek)((Math.Clamp(SelectedWeekStartIndex, 0, 6) + 1) % 7),
                ReminderEnabled = ReminderEnabled,
                TelegramReminderEnabled = TelegramReminderEnabled,
                TelegramBots = TelegramBots.Select(b => b.ToConfig()).ToList(),
                RelayUrl = string.IsNullOrWhiteSpace(RelayUrl) ? null : RelayUrl.Trim(),
                RelayToken = string.IsNullOrWhiteSpace(RelayToken) ? null : RelayToken.Trim(),
                ReminderTime = rules.FirstOrDefault(r => r.Type == ReminderRuleType.DayBeforeAtTime)?.TimeOfDay
                               ?? new TimeSpan(20, 0, 0),
                ReminderRules = rules,
                HolidayRegionCode = region,
                PublicHolidays = PublicHolidays.Select(h => h.ToHoliday(region)).OrderBy(h => h.Date).ToList(),
                CurrentEmployeeName = currentName,
                GeminiApiKey = string.IsNullOrWhiteSpace(GeminiApiKey) ? null : GeminiApiKey.Trim(),
                GeminiModel = string.IsNullOrWhiteSpace(GeminiModel)
                    ? GeminiRosterVisionService.DefaultModelId
                    : GeminiModel.Trim()
            };

            await _settingsRepository.SaveAsync(settings);
            _formatService.Apply(settings);
            _loc.SetLanguage(language);
            RefreshReminderTypeOptions();
            RefreshBreakCompareOptions();
            RefreshHolidayRegionOptions();
            RefreshAllRuleSummaries();
            RefreshAllBreakSummaries();
            foreach (var h in PublicHolidays)
                h.Refresh(_formatService);
            RefreshMenu();
            NotifyLoc();

            if (ReminderEnabled)
            {
                var granted = await ShiftReminderService.RequestPermissionIfNeededAsync();
                if (!granted)
                {
                    await Shell.Current.DisplayAlertAsync(
                        _loc.T("tip"),
                        _loc.T("reminder_permission_denied"),
                        _loc.T("ok"));
                }
            }

            var schedule = await _reminderService.RescheduleAllAsync();
            ReminderScheduleHint = FormatReminderScheduleHint(schedule);
            var msg = string.IsNullOrWhiteSpace(ReminderScheduleHint)
                ? _loc.T("saved_msg")
                : $"{_loc.T("saved_msg")}\n{ReminderScheduleHint}";
            await Shell.Current.DisplayAlertAsync(_loc.T("saved_ok"), msg, "OK");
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
