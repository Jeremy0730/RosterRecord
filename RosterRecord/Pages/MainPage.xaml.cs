namespace RosterRecord.Pages;

public partial class MainPage : ContentPage
{
    private readonly MainPageModel _model;
    private readonly LiveRefresh _liveRefresh;

    public MainPage(MainPageModel model)
    {
        InitializeComponent();
        _model = model;
        BindingContext = model;
        // Reload on resume, at midnight, and 30 min after the next listed shift ends (it then turns "past").
        _liveRefresh = new LiveRefresh(this, LoadAsync, () => _model.UpcomingShifts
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

    private async Task LoadAsync()
    {
        if (_model.AppearingCommand.CanExecute(null))
            await _model.AppearingCommand.ExecuteAsync(null);
    }
}
