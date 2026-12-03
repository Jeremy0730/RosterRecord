using RosterRecord.PageModels;

namespace RosterRecord.Pages;

public partial class EditShiftPage : ContentPage
{
    public EditShiftPage(EditShiftPageModel model)
    {
        InitializeComponent();
        BindingContext = model;
    }
}
