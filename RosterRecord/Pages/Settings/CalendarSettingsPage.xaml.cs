using RosterRecord.PageModels;

namespace RosterRecord.Pages.Settings;

public partial class CalendarSettingsPage : ContentPage
{
    private readonly SettingsPageModel _model;

    public CalendarSettingsPage(SettingsPageModel model)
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
