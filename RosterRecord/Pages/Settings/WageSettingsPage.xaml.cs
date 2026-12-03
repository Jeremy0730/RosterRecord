using RosterRecord.PageModels;

namespace RosterRecord.Pages.Settings;

public partial class WageSettingsPage : ContentPage
{
    private readonly SettingsPageModel _model;

    public WageSettingsPage(SettingsPageModel model)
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
