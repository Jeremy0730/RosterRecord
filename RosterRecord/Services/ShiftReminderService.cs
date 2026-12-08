using Plugin.LocalNotification;
using Plugin.LocalNotification.Core.Models;
using Plugin.LocalNotification.Core.Models.AndroidOption;
using RosterRecord.Data;
using RosterRecord.Models;

namespace RosterRecord.Services;

public sealed record ReminderScheduleResult(
    int ScheduledCount,
    DateTimeOffset? NextNotifyAt);

public class ShiftReminderService
{
    public const string AndroidChannelId = "shift_reminders";

    private readonly SettingsRepository _settingsRepository;
    private readonly ShiftRepository _shiftRepository;
    private readonly EmployeeRepository _employeeRepository;
    private readonly AppFormatService _formatService;
    private readonly LocalizationService _loc;
    private readonly ReminderRelayService _relayService;
    private readonly SemaphoreSlim _rescheduleLock = new(1, 1);

    public ShiftReminderService(
        SettingsRepository settingsRepository,
        ShiftRepository shiftRepository,
        EmployeeRepository employeeRepository,
        AppFormatService formatService,
        LocalizationService loc,
        ReminderRelayService relayService)
    {
        _relayService = relayService;
        _settingsRepository = settingsRepository;
        _shiftRepository = shiftRepository;
        _employeeRepository = employeeRepository;
        _formatService = formatService;
        _loc = loc;
    }

    public async Task<ReminderScheduleResult> RescheduleAllAsync()
    {
        if (!await _rescheduleLock.WaitAsync(0))
            return new ReminderScheduleResult(0, null);

        try
        {
            var settings = await _settingsRepository.GetAsync();
            var relayReminders = new List<RelayReminder>();
            var result = await RescheduleAllCoreAsync(settings, relayReminders);
            // Upload in the background: the NAS may be unreachable (phone away from home);
            // the list is kept and retried when the app comes back to the foreground.
            _ = _relayService.SyncAsync(settings, relayReminders);
            return result;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"RescheduleAll failed: {ex}");
            return new ReminderScheduleResult(0, null);
        }
        finally
        {
            _rescheduleLock.Release();
        }
    }

    public async Task RetryRelayAsync() =>
        await _relayService.RetryPendingAsync(await _settingsRepository.GetAsync());

    private async Task<ReminderScheduleResult> RescheduleAllCoreAsync(AppSettings settings, List<RelayReminder> relayReminders)
    {
        _formatService.Apply(settings);
        _loc.SetLanguage(settings.Language);

        if (string.IsNullOrWhiteSpace(settings.CurrentEmployeeName) ||
            !settings.ReminderEnabled)
        {
            try
            {
                LocalNotificationCenter.Current.CancelAll();
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"CancelAll notifications failed: {ex}");
            }

            return new ReminderScheduleResult(0, null);
        }

        var permitted = await AreNotificationsPermittedAsync();
        if (!permitted)
            return new ReminderScheduleResult(0, null);

        try
        {
            LocalNotificationCenter.Current.CancelAll();
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"CancelAll notifications failed: {ex}");
        }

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
                var rangeText = shift.EndTime.HasValue
                    ? _formatService.FormatTimeRange(shift.StartTime, shift.EndTime.Value)
                    : $"{startText} (待更新)";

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
                var title = _loc.T(titleKey);

                try
                {
                    var request = new NotificationRequest
                    {
                        NotificationId = BuildNotificationId(shift.Id, ruleIndex),
                        Title = title,
                        Description = description,
                        ReturningData = "shift_reminder",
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
                        ReminderRelayService.ComposeText(title, description)));
                    scheduledCount++;
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"Show notification failed: {ex}");
                }

                if (nextAt is null || notifyOffset < nextAt)
                    nextAt = notifyOffset;
            }
        }

        return new ReminderScheduleResult(scheduledCount, nextAt);
    }

    private static int BuildNotificationId(int shiftId, int ruleIndex)
    {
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
