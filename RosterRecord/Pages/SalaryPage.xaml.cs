using RosterRecord.PageModels;

namespace RosterRecord.Pages;

public partial class SalaryPage : ContentPage
{
    private readonly SalaryPageModel _model;
    private readonly LiveRefresh _liveRefresh;

    public SalaryPage(SalaryPageModel model)
    {
        InitializeComponent();
        _model = model;
        BindingContext = model;
        // Reload on resume, at midnight, and 30 min after the next listed shift ends (it then turns "past").
        // The chosen date range is kept.
        _liveRefresh = new LiveRefresh(this, _model.OnAppearingAsync, () => _model.RangeShifts
            .Where(s => !s.IsPast)
            .Select(s => (DateTime?)s.GetPastAt())
            .Min());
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
