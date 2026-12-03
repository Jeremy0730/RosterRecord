using RosterRecord.PageModels;

namespace RosterRecord.Pages;

public partial class ImportRosterPage : ContentPage
{
    private readonly ImportRosterPageModel _model;

    public ImportRosterPage(ImportRosterPageModel model)
    {
        InitializeComponent();
        _model = model;
        BindingContext = model;
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        await _model.OnAppearingAsync();
    }
}
