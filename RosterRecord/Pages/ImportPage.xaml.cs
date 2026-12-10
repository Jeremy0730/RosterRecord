using RosterRecord.PageModels;

namespace RosterRecord.Pages;

public partial class ImportPage : ContentPage
{
    private readonly ImportPageModel _model;

    public ImportPage(ImportPageModel model)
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
