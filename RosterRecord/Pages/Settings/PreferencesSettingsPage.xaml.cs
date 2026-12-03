using RosterRecord.PageModels;

namespace RosterRecord.Pages.Settings;

public partial class PreferencesSettingsPage : ContentPage
{
    private readonly SettingsPageModel _model;

    public PreferencesSettingsPage(SettingsPageModel model)
    {
        InitializeComponent();
        _model = model;
        BindingContext = model;
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        await _model.LoadAsync();
    }
}
