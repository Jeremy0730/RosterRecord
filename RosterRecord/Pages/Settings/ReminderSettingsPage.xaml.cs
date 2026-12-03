using RosterRecord.PageModels;

namespace RosterRecord.Pages.Settings;

public partial class ReminderSettingsPage : ContentPage
{
    private readonly SettingsPageModel _model;

    public ReminderSettingsPage(SettingsPageModel model)
    {
        InitializeComponent();
        _model = model;
        BindingContext = model;
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        // Do not RescheduleAll on every open — that re-syncs Reminder Server and can freeze the UI.
        await _model.LoadAsync();
    }
}
