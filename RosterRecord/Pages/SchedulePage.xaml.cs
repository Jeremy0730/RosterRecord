using RosterRecord.PageModels;

namespace RosterRecord.Pages;

public partial class SchedulePage : ContentPage
{
    private readonly SchedulePageModel _model;

    public SchedulePage(SchedulePageModel model)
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
