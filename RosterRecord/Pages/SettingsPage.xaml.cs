namespace RosterRecord.Pages;

public partial class SettingsPage : ContentPage
{
    private readonly SettingsPageModel _model;

    public SettingsPage(SettingsPageModel model)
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
