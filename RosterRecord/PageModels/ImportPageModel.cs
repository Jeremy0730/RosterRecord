using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RosterRecord.Services;

namespace RosterRecord.PageModels;

/// <summary>
/// One import page: "选择班表" / "选择打卡记录" pick and recognize a photo, "导入" saves whichever
/// kind was picked last. The roster and punch-card logic live in their own page models.
/// </summary>
public partial class ImportPageModel : ObservableObject
{
    private readonly LocalizationService _loc;

    public ImportRosterPageModel Roster { get; }
    public ImportPunchPageModel Punch { get; }

    [ObservableProperty] private bool _isRosterMode;
    [ObservableProperty] private bool _isPunchMode;
    [ObservableProperty] private string _pageTitle = string.Empty;
    [ObservableProperty] private string _pickRosterLabel = string.Empty;
    [ObservableProperty] private string _pickPunchLabel = string.Empty;
    [ObservableProperty] private string _importLabel = string.Empty;

    public bool IsBusy => Roster.IsBusy || Punch.IsBusy;

    public ImportPageModel(ImportRosterPageModel roster, ImportPunchPageModel punch, LocalizationService loc)
    {
        Roster = roster;
        Punch = punch;
        _loc = loc;
        Roster.PropertyChanged += OnChildChanged;
        Punch.PropertyChanged += OnChildChanged;
        ApplyLabels();
    }

    private void OnChildChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(ImportRosterPageModel.IsBusy) or null)
            OnPropertyChanged(nameof(IsBusy));
    }

    public async Task OnAppearingAsync()
    {
        await Roster.OnAppearingAsync();
        await Punch.OnAppearingAsync();
        ApplyLabels();
    }

    private void ApplyLabels()
    {
        PageTitle = _loc.T("nav_import");
        PickRosterLabel = _loc.T("import_pick_roster");
        PickPunchLabel = _loc.T("import_pick_punch");
        ImportLabel = _loc.T("import_do");
    }

    [RelayCommand]
    private async Task PickRosterAsync()
    {
        if (IsBusy) return;
        IsRosterMode = true;
        IsPunchMode = false;
        await Roster.PickAndRecognizeAsync();
    }

    [RelayCommand]
    private async Task PickPunchAsync()
    {
        if (IsBusy) return;
        IsPunchMode = true;
        IsRosterMode = false;
        await Punch.PickAndRecognizeAsync();
    }

    [RelayCommand]
    private async Task ImportAsync()
    {
        if (IsRosterMode)
            await Roster.SaveCommand.ExecuteAsync(null);
        else if (IsPunchMode)
            await Punch.SaveCommand.ExecuteAsync(null);
        else
            await Shell.Current.DisplayAlertAsync(_loc.T("tip"), _loc.T("import_choose_first"), _loc.T("ok"));
    }
}
