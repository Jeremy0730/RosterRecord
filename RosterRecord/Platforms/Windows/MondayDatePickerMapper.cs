using Microsoft.Maui.Handlers;

namespace RosterRecord.Platforms.Windows;

public static class MondayDatePickerMapper
{
    public static void Configure()
    {
        DatePickerHandler.Mapper.AppendToMapping("WeekStartsMonday", static (handler, _) =>
        {
            if (handler.PlatformView is Microsoft.UI.Xaml.Controls.CalendarDatePicker picker)
                picker.FirstDayOfWeek = (global::Windows.Globalization.DayOfWeek)(int)RosterRecord.Services.RosterParserService.FirstDayOfWeek;
        });
    }
}
