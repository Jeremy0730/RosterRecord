using System.ComponentModel;
using CommunityToolkit.Maui.Alerts;
using CommunityToolkit.Maui.Core;
using RosterRecord.Services;
using Font = Microsoft.Maui.Font;

namespace RosterRecord;

public partial class AppShell : Shell
{
    private readonly LocalizationService _loc;

    public AppShell(LocalizationService loc)
    {
        _loc = loc;
        InitializeComponent();

        var currentTheme = Application.Current!.RequestedTheme;
        ThemeSegmentedControl.SelectedIndex = currentTheme == AppTheme.Light ? 0 : 1;

        ApplyFlyoutTitles();
        _loc.PropertyChanged += OnLocalizationChanged;
    }

    private void OnLocalizationChanged(object? sender, PropertyChangedEventArgs e) =>
        MainThread.BeginInvokeOnMainThread(ApplyFlyoutTitles);

    private void ApplyFlyoutTitles()
    {
        var appTitle = _loc.T("app_title");
        Title = appTitle;
        HomeItem.Title = _loc.T("nav_home");
        ImportItem.Title = _loc.T("nav_import");
        ImportRosterItem.Title = _loc.T("nav_import_roster");
        PunchItem.Title = _loc.T("nav_punch");
        ScheduleItem.Title = _loc.T("nav_schedule");
        SalaryItem.Title = _loc.T("nav_stats");
        SettingsItem.Title = _loc.T("nav_settings");
        FlyoutHeader = null;

        if (Application.Current?.Windows is { Count: > 0 } windows)
        {
            foreach (var window in windows)
                window.Title = appTitle;
        }
    }

    public static async Task DisplaySnackbarAsync(string message)
    {
        CancellationTokenSource cancellationTokenSource = new CancellationTokenSource();

        var snackbarOptions = new SnackbarOptions
        {
            BackgroundColor = Color.FromArgb("#FF3300"),
            TextColor = Colors.White,
            ActionButtonTextColor = Colors.Yellow,
            CornerRadius = new CornerRadius(0),
            Font = Font.SystemFontOfSize(18),
            ActionButtonFont = Font.SystemFontOfSize(14)
        };

        var snackbar = Snackbar.Make(message, visualOptions: snackbarOptions);
        await snackbar.Show(cancellationTokenSource.Token);
    }

    public static async Task DisplayToastAsync(string message)
    {
        if (OperatingSystem.IsWindows())
            return;

        var toast = Toast.Make(message, textSize: 18);
        var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await toast.Show(cts.Token);
    }

    private void SfSegmentedControl_SelectionChanged(object? sender, Syncfusion.Maui.Toolkit.SegmentedControl.SelectionChangedEventArgs e)
    {
        Application.Current!.UserAppTheme = e.NewIndex == 0 ? AppTheme.Light : AppTheme.Dark;
    }
}
