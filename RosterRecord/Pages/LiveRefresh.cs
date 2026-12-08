namespace RosterRecord.Pages;

/// <summary>
/// Re-runs a page's load when the app comes back from the background (OnAppearing does not fire
/// then), when the date changes, and at an optional moment such as the next shift's clock-out.
/// Call <see cref="Start"/> from OnAppearing and <see cref="Stop"/> from OnDisappearing.
/// </summary>
public sealed class LiveRefresh
{
    private readonly ContentPage _page;
    private readonly Func<Task> _refresh;
    private readonly Func<DateTime?>? _nextChange;
    private IDispatcherTimer? _timer;
    private Window? _window;
    private DateTime _loadedDay;
    private bool _running;

    public LiveRefresh(ContentPage page, Func<Task> refresh, Func<DateTime?>? nextChange = null)
    {
        _page = page;
        _refresh = refresh;
        _nextChange = nextChange;
    }

    public async Task Start()
    {
        _window = _page.Window;
        if (_window is not null)
        {
            _window.Resumed -= OnResumed;
            _window.Resumed += OnResumed;
        }

        if (_timer is null)
        {
            _timer = _page.Dispatcher.CreateTimer();
            _timer.Interval = TimeSpan.FromSeconds(30);
            _timer.Tick += OnTick;
        }
        _timer.Start();

        await RefreshAsync();
    }

    public void Stop()
    {
        if (_window is not null)
            _window.Resumed -= OnResumed;
        _window = null;
        _timer?.Stop();
    }

    private async void OnResumed(object? sender, EventArgs e) => await RefreshAsync();

    private async void OnTick(object? sender, EventArgs e)
    {
        var next = _nextChange?.Invoke();
        if (DateTime.Today != _loadedDay || (next is not null && DateTime.Now >= next.Value))
            await RefreshAsync();
    }

    private async Task RefreshAsync()
    {
        if (_running)
            return;

        _running = true;
        _loadedDay = DateTime.Today;
        try
        {
            await _refresh();
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Page refresh failed: {ex}");
        }
        finally
        {
            _running = false;
        }
    }
}
