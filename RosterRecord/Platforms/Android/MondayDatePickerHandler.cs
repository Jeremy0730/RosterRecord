using Android.App;
using Microsoft.Maui.Handlers;

namespace RosterRecord.Platforms.Android;

public sealed class MondayDatePickerHandler : DatePickerHandler
{
    protected override DatePickerDialog CreateDatePickerDialog(int year, int month, int day)
    {
        var dialog = base.CreateDatePickerDialog(year, month, day);
        dialog.DatePicker.FirstDayOfWeek = (int)Java.Util.Calendar.Monday;
        return dialog;
    }
}
