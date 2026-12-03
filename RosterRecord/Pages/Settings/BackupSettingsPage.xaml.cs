using RosterRecord.PageModels;

namespace RosterRecord.Pages.Settings;

public partial class BackupSettingsPage : ContentPage
{
    public BackupSettingsPage(SettingsPageModel model)
    {
        InitializeComponent();
        BindingContext = model;
    }
}
