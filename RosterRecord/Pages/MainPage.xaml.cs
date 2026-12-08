namespace RosterRecord.Pages;

public partial class MainPage : ContentPage
{
    private readonly MainPageModel _model;
    private IDispatcherTimer? _dayTimer;
    private Window? _window;
    private DateTime _loadedDay;

    public MainPage(MainPageModel model)
    {
        InitializeComponent();
        _model = model;
        BindingContext = model;
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();

        // OnAppearing does not fire when the app comes back from the background, so past/upcoming
        // colours would stay as of the day the list was loaded. Refresh on resume and at midnight.
        _window = Window;
        if (_window is not null)
            _window.Resumed += OnWindowResumed;

        if (_dayTimer is null)
        {
            _dayTimer = Dispatcher.CreateTimer();
            _dayTimer.Interval = TimeSpan.FromMinutes(1);
            _dayTimer.Tick += OnDayTimerTick;
        }
        _dayTimer.Start();

        await RefreshAsync();
    }

    protected override void OnDisappearing()
    {
        if (_window is not null)
            _window.Resumed -= OnWindowResumed;
        _window = null;
        _dayTimer?.Stop();
        base.OnDisappearing();
    }

    private async void OnWindowResumed(object? sender, EventArgs e) => await RefreshAsync();

    private async void OnDayTimerTick(object? sender, EventArgs e)
    {
        if (DateTime.Today != _loadedDay)
            await RefreshAsync();
    }

    private async Task RefreshAsync()
    {
        _loadedDay = DateTime.Today;
        if (_model.AppearingCommand.CanExecute(null))
            await _model.AppearingCommand.ExecuteAsync(null);
    }
}
