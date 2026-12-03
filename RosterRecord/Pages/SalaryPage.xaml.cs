using RosterRecord.PageModels;

namespace RosterRecord.Pages;

public partial class SalaryPage : ContentPage
{
    private readonly SalaryPageModel _model;

    public SalaryPage(SalaryPageModel model)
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
