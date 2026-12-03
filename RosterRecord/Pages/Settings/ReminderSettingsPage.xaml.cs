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
        await _model.LoadAsync();
        await _model.RefreshReminderScheduleHintAsync();
    }
}
