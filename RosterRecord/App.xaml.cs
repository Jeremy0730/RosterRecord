using RosterRecord.Data;
using RosterRecord.Services;

namespace RosterRecord;

public partial class App : Application
{
    private readonly SettingsRepository _settingsRepository;
    private readonly AppFormatService _formatService;
    private readonly LocalizationService _localization;
    private readonly IServiceProvider _services;
    private bool _remindersBootstrapped;

    public App(
        SettingsRepository settingsRepository,
        AppFormatService formatService,
        LocalizationService localization,
        IServiceProvider services)
    {
        _settingsRepository = settingsRepository;
        _formatService = formatService;
        _localization = localization;
        _services = services;
        InitializeComponent();
        _ = LoadDisplaySettingsAsync();
    }

    private async Task LoadDisplaySettingsAsync()
    {
        var settings = await _settingsRepository.GetAsync();
        _formatService.Apply(settings);
        _localization.SetLanguage(settings.Language);
    }

    private async Task BootstrapRemindersAsync()
    {
        try
        {
            var settings = await _settingsRepository.GetAsync();
            if (settings.ReminderEnabled)
                await ShiftReminderService.RequestPermissionIfNeededAsync();

            var reminderService = _services.GetRequiredService<ShiftReminderService>();
            await reminderService.RescheduleAllAsync();
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Reminder bootstrap failed: {ex}");
        }
    }

    protected override Window CreateWindow(IActivationState? activationState)
    {
        var shell = _services.GetRequiredService<AppShell>();
        var window = new Window(shell)
        {
            Title = _localization.T("app_title")
        };
        window.Activated += (_, _) =>
        {
            if (_remindersBootstrapped)
                return;

            _remindersBootstrapped = true;
            window.Title = _localization.T("app_title");
            _ = BootstrapRemindersAsync();
        };
        // Reminder list that could not reach the NAS (phone was away from home): try again.
        window.Resumed += async (_, _) =>
        {
            try
            {
                await _services.GetRequiredService<ShiftReminderService>().RetryRelayAsync();
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Relay retry failed: {ex}");
            }
        };
        return window;
    }
}
