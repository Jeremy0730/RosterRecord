using RosterRecord.Models;

namespace RosterRecord.Services;

public class HolidayRegionOption
{
    public string Code { get; init; } = string.Empty;
    public string DisplayNameZh { get; init; } = string.Empty;
    public string DisplayNameEn { get; init; } = string.Empty;

    public string Display(bool chinese) => chinese ? DisplayNameZh : DisplayNameEn;
}

public static class HolidayImportService
{
    public static IReadOnlyList<HolidayRegionOption> Regions { get; } =
    [
        new() { Code = "AU", DisplayNameZh = "澳大利亚（联邦）", DisplayNameEn = "Australia (National)" },
        new() { Code = "AU-NT", DisplayNameZh = "澳大利亚 - 北领地 (NT)", DisplayNameEn = "Australia - Northern Territory" },
        new() { Code = "AU-NSW", DisplayNameZh = "澳大利亚 - 新南威尔士 (NSW)", DisplayNameEn = "Australia - New South Wales" },
        new() { Code = "AU-VIC", DisplayNameZh = "澳大利亚 - 维多利亚 (VIC)", DisplayNameEn = "Australia - Victoria" },
        new() { Code = "AU-QLD", DisplayNameZh = "澳大利亚 - 昆士兰 (QLD)", DisplayNameEn = "Australia - Queensland" },
        new() { Code = "AU-WA", DisplayNameZh = "澳大利亚 - 西澳 (WA)", DisplayNameEn = "Australia - Western Australia" },
        new() { Code = "AU-SA", DisplayNameZh = "澳大利亚 - 南澳 (SA)", DisplayNameEn = "Australia - South Australia" },
        new() { Code = "AU-TAS", DisplayNameZh = "澳大利亚 - 塔斯马尼亚 (TAS)", DisplayNameEn = "Australia - Tasmania" },
        new() { Code = "AU-ACT", DisplayNameZh = "澳大利亚 - 首都领地 (ACT)", DisplayNameEn = "Australia - ACT" },
        new() { Code = "CN", DisplayNameZh = "中国（法定节假日·固定日）", DisplayNameEn = "China (fixed statutory dates)" },
    ];

    public static List<PublicHoliday> Import(string regionCode, int year)
    {
        var list = new List<PublicHoliday>();
        var code = regionCode.Trim().ToUpperInvariant();

        void Add(DateTime date, string name) =>
            list.Add(new PublicHoliday { Date = date.Date, Name = name, RegionCode = code });

        // Common AU national-ish set
        void AddAuNational()
        {
            Add(new DateTime(year, 1, 1), "New Year's Day");
            Add(Observed(new DateTime(year, 1, 26)), "Australia Day");
            var easter = EasterSunday(year);
            Add(easter.AddDays(-2), "Good Friday");
            Add(easter.AddDays(1), "Easter Monday");
            Add(new DateTime(year, 4, 25), "Anzac Day");
            Add(new DateTime(year, 12, 25), "Christmas Day");
            Add(new DateTime(year, 12, 26), "Boxing Day");
        }

        switch (code)
        {
            case "AU":
                AddAuNational();
                break;

            case "AU-NT":
                AddAuNational();
                Add(NthWeekdayOfMonth(year, 5, DayOfWeek.Monday, 1), "May Day");
                Add(NthWeekdayOfMonth(year, 8, DayOfWeek.Monday, 1), "Picnic Day");
                break;

            case "AU-NSW":
            case "AU-ACT":
                AddAuNational();
                Add(NthWeekdayOfMonth(year, 6, DayOfWeek.Monday, 2), "King's Birthday");
                Add(NthWeekdayOfMonth(year, 10, DayOfWeek.Monday, 1), "Labour Day");
                break;

            case "AU-VIC":
                AddAuNational();
                Add(NthWeekdayOfMonth(year, 3, DayOfWeek.Monday, 2), "Labour Day");
                Add(NthWeekdayOfMonth(year, 6, DayOfWeek.Monday, 2), "King's Birthday");
                Add(NthWeekdayOfMonth(year, 11, DayOfWeek.Tuesday, 1), "Melbourne Cup");
                break;

            case "AU-QLD":
                AddAuNational();
                Add(NthWeekdayOfMonth(year, 5, DayOfWeek.Monday, 1), "Labour Day");
                Add(NthWeekdayOfMonth(year, 10, DayOfWeek.Monday, 1), "King's Birthday");
                break;

            case "AU-WA":
                AddAuNational();
                Add(NthWeekdayOfMonth(year, 3, DayOfWeek.Monday, 1), "Labour Day");
                Add(NthWeekdayOfMonth(year, 6, DayOfWeek.Monday, 1), "Western Australia Day");
                Add(LastWeekdayOfMonth(year, 9, DayOfWeek.Monday), "King's Birthday");
                break;

            case "AU-SA":
                AddAuNational();
                Add(NthWeekdayOfMonth(year, 3, DayOfWeek.Monday, 2), "Adelaide Cup / March public holiday");
                Add(NthWeekdayOfMonth(year, 6, DayOfWeek.Monday, 2), "King's Birthday");
                Add(new DateTime(year, 12, 26), "Proclamation Day");
                break;

            case "AU-TAS":
                AddAuNational();
                Add(NthWeekdayOfMonth(year, 2, DayOfWeek.Monday, 2), "Regal / Recreation Day approx");
                Add(NthWeekdayOfMonth(year, 6, DayOfWeek.Monday, 2), "King's Birthday");
                break;

            case "CN":
                Add(new DateTime(year, 1, 1), "元旦 New Year");
                Add(new DateTime(year, 5, 1), "劳动节 Labour Day");
                Add(new DateTime(year, 5, 2), "劳动节假期");
                Add(new DateTime(year, 5, 3), "劳动节假期");
                Add(new DateTime(year, 10, 1), "国庆节 National Day");
                Add(new DateTime(year, 10, 2), "国庆节假期");
                Add(new DateTime(year, 10, 3), "国庆节假期");
                Add(new DateTime(year, 10, 4), "国庆节假期");
                Add(new DateTime(year, 10, 5), "国庆节假期");
                Add(new DateTime(year, 10, 6), "国庆节假期");
                Add(new DateTime(year, 10, 7), "国庆节假期");
                break;

            default:
                AddAuNational();
                break;
        }

        return list
            .GroupBy(h => h.Date.Date)
            .Select(g => g.First())
            .OrderBy(h => h.Date)
            .ToList();
    }

    public static List<PublicHoliday> Merge(IEnumerable<PublicHoliday> existing, IEnumerable<PublicHoliday> imported)
    {
        var map = existing.ToDictionary(h => h.Date.Date, h => h);
        foreach (var item in imported)
            map[item.Date.Date] = item;
        return map.Values.OrderBy(h => h.Date).ToList();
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

    private static DateTime LastWeekdayOfMonth(int year, int month, DayOfWeek day)
    {
        var date = new DateTime(year, month, DateTime.DaysInMonth(year, month));
        while (date.DayOfWeek != day)
            date = date.AddDays(-1);
        return date;
    }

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
