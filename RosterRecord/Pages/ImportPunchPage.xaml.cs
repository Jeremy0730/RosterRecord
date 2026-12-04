using RosterRecord.PageModels;

namespace RosterRecord.Pages;

public partial class ImportPunchPage : ContentPage
{
    private readonly ImportPunchPageModel _model;

    public ImportPunchPage(ImportPunchPageModel model)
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
