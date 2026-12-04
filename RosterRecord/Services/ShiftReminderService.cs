using Plugin.LocalNotification;
using Plugin.LocalNotification.Core.Models;
using Plugin.LocalNotification.Core.Models.AndroidOption;
using Plugin.LocalNotification.EventArgs;
using RosterRecord.Data;
using RosterRecord.Models;

namespace RosterRecord.Services;

public sealed record ReminderScheduleResult(int ScheduledCount, DateTimeOffset? NextNotifyAt);

public class ShiftReminderService
{
    public const string AndroidChannelId = "shift_reminders";

    private readonly SettingsRepository _settingsRepository;
    private readonly ShiftRepository _shiftRepository;
    private readonly EmployeeRepository _employeeRepository;
    private readonly AppFormatService _formatService;
    private readonly LocalizationService _loc;
    private readonly TelegramNotificationService _telegramService;
    private readonly ReminderRelayService _relayService;
    private bool _notificationHooked;
    private readonly HashSet<int> _pushedNotificationIds = [];
    private readonly object _pushLock = new();

    public ShiftReminderService(
        SettingsRepository settingsRepository,
        ShiftRepository shiftRepository,
        EmployeeRepository employeeRepository,
        AppFormatService formatService,
        LocalizationService loc,
        TelegramNotificationService telegramService,
        ReminderRelayService relayService)
    {
        _settingsRepository = settingsRepository;
        _shiftRepository = shiftRepository;
        _employeeRepository = employeeRepository;
        _formatService = formatService;
        _loc = loc;
        _telegramService = telegramService;
        _relayService = relayService;
        HookNotificationReceived();
    }

    private void HookNotificationReceived()
    {
        if (_notificationHooked)
            return;

        _notificationHooked = true;
        // Awaited by the plugin before the notification popup; keeps the process alive long enough
        // for the HTTP call when a scheduled alarm starts a dead process.
        LocalNotificationCenter.Current.NotificationReceiving = OnNotificationReceiving;
        LocalNotificationCenter.Current.NotificationReceived += OnNotificationReceived;
    }

    private Task<NotificationEventReceivingArgs> OnNotificationReceiving(NotificationRequest request)
    {
        // Do not await Telegram here: the plugin holds the notification popup until this returns.
        return Task.FromResult(new NotificationEventReceivingArgs
        {
            Request = request,
            Handled = false
        });
    }

    private async void OnNotificationReceived(NotificationEventArgs e)
    {
        await PushTelegramAsync(
            e.Request.NotificationId,
            e.Request.Title,
            e.Request.Description);
    }

    private async Task PushTelegramAsync(int notificationId, string? title, string? description)
    {
        using var keepAlive = BackgroundKeepAlive.Acquire();
        try
        {
            if (!TryMarkPushed(notificationId))
                return;

            var settings = await _settingsRepository.GetAsync();
            // The NAS relay already has this reminder and sends it on time (needed on iOS,
            // where this handler never runs while the app is closed). Don't send it twice.
            if (ReminderRelayService.HandlesTelegram(settings))
                return;

            await _telegramService.SendReminderAsync(
                title ?? string.Empty,
                description ?? string.Empty,
                settings.TelegramReminderEnabled,
                settings.TelegramBots);
        }
        catch (Exception ex)
        {
            UnmarkPushed(notificationId);
            System.Diagnostics.Debug.WriteLine($"Telegram reminder push failed: {ex}");
        }
    }

    private bool TryMarkPushed(int notificationId)
    {
        lock (_pushLock)
        {
            if (!_pushedNotificationIds.Add(notificationId))
                return false;

            return true;
        }
    }

    private void UnmarkPushed(int notificationId)
    {
        lock (_pushLock)
            _pushedNotificationIds.Remove(notificationId);
    }

    public async Task<ReminderScheduleResult> RescheduleAllAsync()
    {
        var settings = await _settingsRepository.GetAsync();
        var relayReminders = new List<RelayReminder>();
        var result = await ScheduleAsync(settings, relayReminders);
        // Upload in the background: the NAS may be unreachable (phone away from home);
        // the list is kept and retried when the app comes back to the foreground.
        _ = _relayService.SyncAsync(settings, relayReminders);
        return result;
    }

    public async Task RetryRelayAsync() =>
        await _relayService.RetryPendingAsync(await _settingsRepository.GetAsync());

    private async Task<ReminderScheduleResult> ScheduleAsync(AppSettings settings, List<RelayReminder> relayReminders)
    {
        _formatService.Apply(settings);
        _loc.SetLanguage(settings.Language);

        if (string.IsNullOrWhiteSpace(settings.CurrentEmployeeName) ||
            !settings.ReminderEnabled)
        {
            LocalNotificationCenter.Current.CancelAll();
            return new ReminderScheduleResult(0, null);
        }

        var permitted = await AreNotificationsPermittedAsync();
        if (!permitted)
            return new ReminderScheduleResult(0, null);

        LocalNotificationCenter.Current.CancelAll();

        var rules = settings.ReminderRules is { Count: > 0 }
            ? settings.ReminderRules
            :
            [
                new ReminderRule
                {
                    Type = ReminderRuleType.DayBeforeAtTime,
                    TimeOfDay = settings.ReminderTime
                }
            ];

        var employee = await _employeeRepository.GetByNameAsync(settings.CurrentEmployeeName);
        if (employee is null)
            return new ReminderScheduleResult(0, null);

        // AlarmClock is the most reliable Android path and does not need SCHEDULE_EXACT_ALARM.
        const AndroidScheduleMode scheduleMode = AndroidScheduleMode.AlarmClock;
        var scheduledCount = 0;
        DateTimeOffset? nextAt = null;
        var shifts = await _shiftRepository.GetUpcomingAsync(employee.Id, DateTime.Today, 30);
        foreach (var shift in shifts)
        {
            for (var ruleIndex = 0; ruleIndex < rules.Count; ruleIndex++)
            {
                var rule = rules[ruleIndex];
                var notifyAt = rule.ResolveNotifyTime(shift.Date, shift.StartTime);
                if (notifyAt is null)
                    continue;

                var notifyOffset = new DateTimeOffset(DateTime.SpecifyKind(notifyAt.Value, DateTimeKind.Local));
                if (notifyOffset <= DateTimeOffset.Now)
                    continue;

                var startText = _formatService.FormatTime(shift.StartTime);
                var rangeText = _formatService.FormatTimeRange(shift.StartTime, shift.EndTime);

                string description;
                if (rule.Type == ReminderRuleType.MinutesBeforeStart)
                {
                    description = string.IsNullOrWhiteSpace(shift.Location)
                        ? string.Format(_loc.T("reminder_body_soon"), shift.EmployeeName, startText, rangeText)
                        : string.Format(_loc.T("reminder_body_soon_loc"), shift.EmployeeName, startText, shift.Location, rangeText);
                }
                else
                {
                    description = string.IsNullOrWhiteSpace(shift.Location)
                        ? string.Format(_loc.T("reminder_body"), shift.EmployeeName, startText, rangeText)
                        : string.Format(_loc.T("reminder_body_loc"), shift.EmployeeName, startText, shift.Location, rangeText);
                }

                var titleKey = rule.Type == ReminderRuleType.MinutesBeforeStart
                    ? "reminder_title_soon"
                    : "reminder_title";

                var request = new NotificationRequest
                {
                    NotificationId = BuildNotificationId(shift.Id, ruleIndex),
                    Title = _loc.T(titleKey),
                    Description = description,
                    Android =
                    {
                        ChannelId = AndroidChannelId,
                        Priority = AndroidPriority.High
                    },
                    Schedule = new NotificationRequestSchedule
                    {
                        NotifyTime = notifyOffset,
                        RepeatType = NotificationRepeat.No,
                        Android =
                        {
                            ScheduleMode = scheduleMode
                        }
                    }
                };

                await LocalNotificationCenter.Current.Show(request);
                relayReminders.Add(new RelayReminder(
                    request.NotificationId,
                    notifyOffset,
                    TelegramNotificationService.ComposeText(request.Title, request.Description)));
                scheduledCount++;
                if (nextAt is null || notifyOffset < nextAt)
                    nextAt = notifyOffset;
            }
        }

        return new ReminderScheduleResult(scheduledCount, nextAt);
    }

    private static int BuildNotificationId(int shiftId, int ruleIndex)
    {
        // Keep stable, unique, and within int range for the notification plugin.
        unchecked
        {
            return shiftId * 100 + ruleIndex + 1;
        }
    }

    public static async Task<bool> RequestPermissionIfNeededAsync()
    {
        try
        {
            if (!UsesOsNotifications())
                return true;

            var permission = CreatePermissionRequest();
            if (!await LocalNotificationCenter.Current.AreNotificationsEnabled(permission))
            {
                var granted = await LocalNotificationCenter.Current.RequestNotificationPermission(permission);
                if (!granted)
                    return false;
            }

            var android = LocalNotificationCenter.AndroidService;
            if (android is not null && !await android.CanScheduleExactNotifications())
                await android.RequestExactAlarmsPermission();

            return await LocalNotificationCenter.Current.AreNotificationsEnabled(permission);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Reminder permission request failed: {ex}");
            return false;
        }
    }

    private static async Task<bool> AreNotificationsPermittedAsync()
    {
        if (!UsesOsNotifications())
            return true;

        try
        {
            return await LocalNotificationCenter.Current.AreNotificationsEnabled();
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Reminder permission check failed: {ex}");
            return false;
        }
    }

    private static bool UsesOsNotifications()
    {
        var platform = DeviceInfo.Current.Platform;
        return platform == DevicePlatform.Android
               || platform == DevicePlatform.iOS
               || platform == DevicePlatform.MacCatalyst;
    }

    private static NotificationPermission CreatePermissionRequest() =>
        new()
        {
            AskPermission = true,
            Android =
            {
                RequestPermissionToScheduleExactAlarm = true
            }
        };
}
