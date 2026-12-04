using CommunityToolkit.Maui;
using Microsoft.Extensions.Logging;
using Plugin.LocalNotification;
using Plugin.LocalNotification.Core.Models.AndroidOption;
using Plugin.Maui.OCR;
using RosterRecord.Pages.Settings;
using RosterRecord.Services;
using Syncfusion.Maui.Toolkit.Hosting;

namespace RosterRecord;

public static class MauiProgram
{
    public static MauiApp CreateMauiApp()
    {
        var builder = MauiApp.CreateBuilder();
        builder
            .UseMauiApp<App>()
            .UseMauiCommunityToolkit()
            .UseOcr()
            .UseLocalNotification(config =>
            {
                config.AddAndroid(android =>
                {
                    android.AddChannel(new AndroidNotificationChannelRequest
                    {
                        Id = ShiftReminderService.AndroidChannelId,
                        Name = "班次提醒",
                        Description = "Shift reminders",
                        Importance = AndroidImportance.High,
                        EnableSound = true,
                        EnableVibration = true
                    });
                });
            })
            .ConfigureSyncfusionToolkit()
            .ConfigureMauiHandlers(handlers =>
            {
#if ANDROID
                handlers.AddHandler<Microsoft.Maui.Controls.DatePicker, Platforms.Android.MondayDatePickerHandler>();
#elif WINDOWS
                Platforms.Windows.MondayDatePickerMapper.Configure();
#endif
            })
            .ConfigureFonts(fonts =>
            {
                fonts.AddFont("OpenSans-Regular.ttf", "OpenSansRegular");
                fonts.AddFont("OpenSans-Semibold.ttf", "OpenSansSemibold");
                fonts.AddFont("SegoeUI-Semibold.ttf", "SegoeSemibold");
                fonts.AddFont("FluentSystemIcons-Regular.ttf", FluentUI.FontFamily);
            });

#if DEBUG
        builder.Logging.AddDebug();
        builder.Services.AddLogging(configure => configure.AddDebug());
#endif

        builder.Services.AddSingleton<IOcrService>(OcrPlugin.Default);
        builder.Services.AddSingleton(_ => new HttpClient { Timeout = TimeSpan.FromSeconds(90) });
        builder.Services.AddSingleton<GeminiRosterVisionService>();
        builder.Services.AddSingleton<EmployeeRepository>();
        builder.Services.AddSingleton<ShiftRepository>();
        builder.Services.AddSingleton<SettingsRepository>();
        builder.Services.AddSingleton<AppFormatService>();
        builder.Services.AddSingleton<LocalizationService>();
        builder.Services.AddSingleton<RosterParserService>();
        builder.Services.AddSingleton<SalaryCalculatorService>();
        builder.Services.AddSingleton<RosterBackupService>();
        builder.Services.AddSingleton<TelegramNotificationService>();
        builder.Services.AddSingleton<ReminderRelayService>();
        builder.Services.AddSingleton<ShiftReminderService>();
        builder.Services.AddSingleton<ModalErrorHandler>();

        builder.Services.AddSingleton<MainPageModel>();
        builder.Services.AddTransient<ImportRosterPageModel>();
        builder.Services.AddTransient<ImportPunchPageModel>();
        builder.Services.AddTransient<SchedulePageModel>();
        builder.Services.AddTransient<SalaryPageModel>();
        builder.Services.AddSingleton<SettingsPageModel>();

        builder.Services.AddSingleton<AppShell>();
        builder.Services.AddSingleton<MainPage>();
        builder.Services.AddTransient<ImportRosterPage>();
        builder.Services.AddTransient<ImportPunchPage>();
        builder.Services.AddTransient<SchedulePage>();
        builder.Services.AddTransient<SalaryPage>();
        builder.Services.AddTransient<SettingsPage>();
        builder.Services.AddTransient<PreferencesSettingsPage>();
        builder.Services.AddTransient<WageSettingsPage>();
        builder.Services.AddTransient<CalendarSettingsPage>();
        builder.Services.AddTransient<ReminderSettingsPage>();
        builder.Services.AddTransient<BackupSettingsPage>();
        builder.Services.AddTransient<ApiSettingsPage>();

        builder.Services.AddTransientWithShellRoute<EditShiftPage, EditShiftPageModel>("edit-shift");

        Routing.RegisterRoute("settings-preferences", typeof(PreferencesSettingsPage));
        Routing.RegisterRoute("settings-wages", typeof(WageSettingsPage));
        Routing.RegisterRoute("settings-calendar", typeof(CalendarSettingsPage));
        Routing.RegisterRoute("settings-reminders", typeof(ReminderSettingsPage));
        Routing.RegisterRoute("settings-backup", typeof(BackupSettingsPage));
        Routing.RegisterRoute("settings-api", typeof(ApiSettingsPage));

        var app = builder.Build();
        // Subscribe to notification events during CreateMauiApp so Telegram still sends
        // when a scheduled alarm starts the process before any page is created.
        _ = app.Services.GetRequiredService<ShiftReminderService>();
        return app;
    }
}
