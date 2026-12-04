using Android.App;
using Microsoft.Maui.Handlers;

namespace RosterRecord.Platforms.Android;

public sealed class MondayDatePickerHandler : DatePickerHandler
{
    protected override DatePickerDialog CreateDatePickerDialog(int year, int month, int day)
    {
        var dialog = base.CreateDatePickerDialog(year, month, day);
        // Java Calendar: Sunday = 1 … Saturday = 7.
        dialog.DatePicker.FirstDayOfWeek = (int)RosterRecord.Services.RosterParserService.FirstDayOfWeek + 1;
        return dialog;
    }
}
