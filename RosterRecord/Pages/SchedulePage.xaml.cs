using RosterRecord.PageModels;

namespace RosterRecord.Pages;

public partial class SchedulePage : ContentPage
{
    private readonly SchedulePageModel _model;
    private readonly LiveRefresh _liveRefresh;

    public SchedulePage(SchedulePageModel model)
    {
        InitializeComponent();
        _model = model;
        BindingContext = model;
        // Reload on resume and at midnight so the "today" marker follows the date.
        _liveRefresh = new LiveRefresh(this, _model.OnAppearingAsync);
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        await _liveRefresh.Start();
    }

    protected override void OnDisappearing()
    {
        _liveRefresh.Stop();
        base.OnDisappearing();
    }
}
