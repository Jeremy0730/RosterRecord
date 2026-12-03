namespace RosterRecord.Services;

public static class HolidayCalendar
{
    public static bool IsHoliday(DateTime date)
    {
        var d = date.Date;
        return GetHolidays(d.Year).Contains(d);
    }

    public static HashSet<DateTime> GetHolidays(int year)
    {
        var set = new HashSet<DateTime>();

        // Shared / AU (roster locations are in Australia)
        set.Add(new DateTime(year, 1, 1));   // New Year
        set.Add(Observed(new DateTime(year, 1, 26))); // Australia Day
        set.Add(new DateTime(year, 4, 25));  // Anzac Day
        set.Add(new DateTime(year, 12, 25)); // Christmas
        set.Add(new DateTime(year, 12, 26)); // Boxing Day

        var easter = EasterSunday(year);
        set.Add(easter.AddDays(-2)); // Good Friday
        set.Add(easter.AddDays(1));  // Easter Monday

        // NT: May Day (1st Monday in May), Picnic Day (1st Monday in August)
        set.Add(NthWeekdayOfMonth(year, 5, DayOfWeek.Monday, 1));
        set.Add(NthWeekdayOfMonth(year, 8, DayOfWeek.Monday, 1));

        // China statutory (fixed-date subset)
        set.Add(new DateTime(year, 5, 1));  // Labour Day
        set.Add(new DateTime(year, 10, 1)); // National Day
        set.Add(new DateTime(year, 10, 2));
        set.Add(new DateTime(year, 10, 3));

        return set;
    }

    private static DateTime Observed(DateTime date)
    {
        if (date.DayOfWeek == DayOfWeek.Saturday)
            return date.AddDays(2);
        if (date.DayOfWeek == DayOfWeek.Sunday)
            return date.AddDays(1);
        return date;
    }

    private static DateTime NthWeekdayOfMonth(int year, int month, DayOfWeek day, int n)
    {
        var date = new DateTime(year, month, 1);
        while (date.DayOfWeek != day)
            date = date.AddDays(1);
        return date.AddDays(7 * (n - 1));
    }

    // Anonymous Gregorian algorithm
    private static DateTime EasterSunday(int year)
    {
        var a = year % 19;
        var b = year / 100;
        var c = year % 100;
        var d = b / 4;
        var e = b % 4;
        var f = (b + 8) / 25;
        var g = (b - f + 1) / 3;
        var h = (19 * a + b - d - g + 15) % 30;
        var i = c / 4;
        var k = c % 4;
        var l = (32 + 2 * e + 2 * i - h - k) % 7;
        var m = (a + 11 * h + 22 * l) / 451;
        var month = (h + l - 7 * m + 114) / 31;
        var day = ((h + l - 7 * m + 114) % 31) + 1;
        return new DateTime(year, month, day);
    }
}
