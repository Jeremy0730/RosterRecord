using System.Globalization;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using RosterRecord.Models;

namespace RosterRecord.Services;

public class GeminiRosterResult
{
    public List<string> EmployeeNames { get; set; } = [];
    public List<ParsedRosterEntry> Shifts { get; set; } = [];
    public string RawText { get; set; } = string.Empty;
    public DayOfWeek? DetectedStartDay { get; set; }
    public DateTime? Week1StartDate { get; set; }
    public DateTime? Week2StartDate { get; set; }
    public bool HasTwoWeeks { get; set; }
}

public class GeminiRosterVisionService
{
    public const string DefaultModelId = "gemini-3.1-flash-lite";

    public static readonly string[] AvailableModelIds =
    [
        "gemini-3.1-flash-lite",
        "gemini-3.5-flash",
        "gemini-3-flash-preview",
        "gemini-2.5-flash",
        "gemini-2.0-flash",
        "gemini-1.5-flash",
        "gemini-flash-latest"
    ];

    private static readonly string[] FallbackModelIds =
    [
        "gemini-3.5-flash",
        "gemini-2.5-flash",
        "gemini-2.0-flash",
        "gemini-1.5-flash",
        "gemini-flash-latest"
    ];

    private readonly HttpClient _httpClient;

    private static readonly Dictionary<string, DayOfWeek> DayMap = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Monday"] = DayOfWeek.Monday,
        ["Mon"] = DayOfWeek.Monday,
        ["Mo"] = DayOfWeek.Monday,
        ["周一"] = DayOfWeek.Monday,
        ["星期一"] = DayOfWeek.Monday,
        ["Tuesday"] = DayOfWeek.Tuesday,
        ["Tue"] = DayOfWeek.Tuesday,
        ["Tu"] = DayOfWeek.Tuesday,
        ["周二"] = DayOfWeek.Tuesday,
        ["星期二"] = DayOfWeek.Tuesday,
        ["Wednesday"] = DayOfWeek.Wednesday,
        ["Wed"] = DayOfWeek.Wednesday,
        ["We"] = DayOfWeek.Wednesday,
        ["周三"] = DayOfWeek.Wednesday,
        ["星期三"] = DayOfWeek.Wednesday,
        ["Thursday"] = DayOfWeek.Thursday,
        ["Thu"] = DayOfWeek.Thursday,
        ["Th"] = DayOfWeek.Thursday,
        ["周四"] = DayOfWeek.Thursday,
        ["星期四"] = DayOfWeek.Thursday,
        ["Friday"] = DayOfWeek.Friday,
        ["Fri"] = DayOfWeek.Friday,
        ["Fr"] = DayOfWeek.Friday,
        ["周五"] = DayOfWeek.Friday,
        ["星期五"] = DayOfWeek.Friday,
        ["Saturday"] = DayOfWeek.Saturday,
        ["Sat"] = DayOfWeek.Saturday,
        ["Sa"] = DayOfWeek.Saturday,
        ["周六"] = DayOfWeek.Saturday,
        ["星期六"] = DayOfWeek.Saturday,
        ["Sunday"] = DayOfWeek.Sunday,
        ["Sun"] = DayOfWeek.Sunday,
        ["Su"] = DayOfWeek.Sunday,
        ["周日"] = DayOfWeek.Sunday,
        ["星期日"] = DayOfWeek.Sunday,
    };

    public GeminiRosterVisionService(HttpClient httpClient)
    {
        _httpClient = httpClient;
        _httpClient.Timeout = TimeSpan.FromSeconds(120);
    }

    public async Task<GeminiRosterResult> RecognizeAsync(
        byte[] imageBytes,
        string apiKey,
        string? preferredModel = null,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(apiKey))
            throw new InvalidOperationException("请先在设置中填写 Gemini API Key。");

        if (imageBytes.Length == 0)
            throw new InvalidOperationException("图片为空，请重新选择截图。");

        var prompt = """
            You are reading a SCREENSHOT of a computer-made (Excel-style) weekly sales staff roster.
            The text is clean and typed. Read it exactly as printed; do not guess or invent anything.

            LAYOUT (this workplace always uses this form):
            - ONE week only, Monday → Sunday. The top header row has the day names
              Monday, Tuesday, Wednesday, Thursday, Friday, Saturday, Sunday.
            - Under EACH day there are THREE sub-columns, left to right:
                (1) employee name (no header text)  (2) "Start"  (3) "End".
              A shift = one (name, Start, End) triple that sits under ONE day heading, on ONE row.
            - The far-left column holds STORE / LOCATION names in tall merged cells
              (for example "Casuarina", "Gateway", "Alice Springs"). Each store block spans
              several rows; every shift row inside that block belongs to that store.
              Store names are NOT employees.
            - Many rows / triples are empty. Empty triple = no shift. Skip it.
            - There are usually NO calendar dates on this roster.

            HOW TO READ:
            1. Go store block by store block, top to bottom. Within a block go row by row.
            2. In each row, walk the 7 day groups left → right. For every group whose name cell is filled,
               output one shift with that name, that store, that day, and the Start / End from the SAME group.
               Never pair a name with the times of the neighbouring day group, and never move a shift to another row.
            3. Copy times as printed including AM/PM, but WITHOUT seconds: "9:00:00 AM" → "9:00 AM",
               "5:30:00 PM" → "5:30 PM". Do not convert to 24-hour; the app converts. "12:00 PM" is noon.
            4. Names: copy as printed (normally one first name). Similar names are DIFFERENT people:
               "Jeff" ≠ "Jeffrey", "Rene" ≠ "Rachel". Do not merge or correct names.
            5. The same person may work several days, several stores, or twice on the same day — output every shift.
            6. If a name has no Start time, skip it. If Start is present but End is blank, output "end": "".

            Output ONLY JSON in this shape:
            {
              "startDayOfWeek": "Monday",
              "week1StartDate": null,
              "hasTwoWeeks": false,
              "employees": ["Name1", "Name2"],
              "amRows": [],
              "pmRows": [],
              "shifts": [
                { "employeeName": "Name1", "location": "Store A", "dayOfWeek": "Monday",
                  "start": "9:00 AM", "end": "5:30 PM", "weekNumber": 1 },
                { "employeeName": "Name2", "location": "Store B", "dayOfWeek": "Friday",
                  "start": "4:00 PM", "end": "9:00 PM", "weekNumber": 1 }
              ]
            }

            The sample values above are FORMAT ONLY. Read the screenshot; never copy sample names, stores or times.
            "employees" = every distinct person name that appears in a shift.
            If a real date for the week is printed anywhere (e.g. a title like "Week of 5 Oct 2026"),
            put that week's Monday in "week1StartDate" as yyyy-MM-dd; otherwise leave it null.
            """;

        var rawModelText = await GenerateJsonFromImageAsync(prompt, imageBytes, apiKey, preferredModel, ct);
        var parsed = ParseRosterJson(rawModelText);

        return new GeminiRosterResult
        {
            EmployeeNames = parsed.EmployeeNames,
            Shifts = parsed.Shifts,
            RawText = rawModelText,
            DetectedStartDay = parsed.DetectedStartDay,
            Week1StartDate = parsed.Week1StartDate,
            Week2StartDate = parsed.Week2StartDate,
            HasTwoWeeks = parsed.HasTwoWeeks
        };
    }

    private async Task<string> GenerateJsonFromImageAsync(
        string prompt,
        byte[] imageBytes,
        string apiKey,
        string? preferredModel,
        CancellationToken ct)
    {
        var mimeType = DetectMimeType(imageBytes);
        var base64 = Convert.ToBase64String(imageBytes);

        var primary = string.IsNullOrWhiteSpace(preferredModel) ? DefaultModelId : preferredModel.Trim();
        var modelsToTry = new List<string> { primary };
        foreach (var fallback in FallbackModelIds)
        {
            if (!modelsToTry.Contains(fallback, StringComparer.OrdinalIgnoreCase))
                modelsToTry.Add(fallback);
        }

        string? successText = null;
        string? lastError = null;

        foreach (var model in modelsToTry)
        {
            var url = $"https://generativelanguage.googleapis.com/v1beta/models/{model}:generateContent?key={Uri.EscapeDataString(apiKey.Trim())}";
            var highRes = model.Contains("gemini-3", StringComparison.OrdinalIgnoreCase);
            try
            {
                var (ok, body, status) = await PostGenerateAsync(url, prompt, mimeType, base64, highRes, ct);
                if (ok)
                {
                    successText = body;
                    break;
                }

                if (highRes && status == System.Net.HttpStatusCode.BadRequest &&
                    (body.Contains("media_resolution", StringComparison.OrdinalIgnoreCase) ||
                     body.Contains("mediaResolution", StringComparison.OrdinalIgnoreCase)))
                {
                    (ok, body, status) = await PostGenerateAsync(url, prompt, mimeType, base64, highRes: false, ct);
                    if (ok)
                    {
                        successText = body;
                        break;
                    }
                }

                lastError = TryExtractGeminiError(body) ?? $"Gemini 请求失败（{(int)status}）。请检查 API Key 与网络。";
                if (status == System.Net.HttpStatusCode.NotFound)
                    continue;
            }
            catch (Exception ex) when (model != modelsToTry[^1] && ex is not InvalidOperationException)
            {
                lastError = ex.Message;
            }
        }

        if (successText is null)
            throw new InvalidOperationException(lastError ?? "Gemini 请求失败。请检查网络或 API Key。");

        return ExtractModelText(successText);
    }

    private async Task<(bool Ok, string Body, System.Net.HttpStatusCode Status)> PostGenerateAsync(
        string url,
        string prompt,
        string mimeType,
        string base64,
        bool highRes,
        CancellationToken ct)
    {
        object imagePart = highRes
            ? new
            {
                inline_data = new { mime_type = mimeType, data = base64 },
                media_resolution = new { level = "MEDIA_RESOLUTION_HIGH" }
            }
            : new
            {
                inline_data = new { mime_type = mimeType, data = base64 }
            };

        object generationConfig = highRes
            ? new { temperature = 0.05, responseMimeType = "application/json", mediaResolution = "MEDIA_RESOLUTION_HIGH" }
            : new { temperature = 0.05, responseMimeType = "application/json" };

        var requestBody = new
        {
            contents = new[]
            {
                new
                {
                    parts = new object[]
                    {
                        new { text = prompt },
                        imagePart
                    }
                }
            },
            generationConfig
        };

        using var response = await _httpClient.PostAsJsonAsync(url, requestBody, ct);
        var body = await response.Content.ReadAsStringAsync(ct);
        return (response.IsSuccessStatusCode, body, response.StatusCode);
    }

    public List<ParsedRosterEntry> FilterForEmployee(
        IEnumerable<ParsedRosterEntry> shifts,
        string employeeName,
        int? weekFilter = null,
        DayOfWeek weekStartDay = WeekConfig.StartDay)
    {
        var filtered = shifts
            .Where(s =>
            {
                if (!NamesEqual(s.EmployeeName, employeeName))
                    return false;

                if (weekFilter.HasValue && weekFilter.Value > 0)
                    return s.WeekNumber == weekFilter.Value;

                return true;
            });

        // Deduplicate only identical duplicate shifts (preserve both AM and PM split shifts)
        return filtered
            .GroupBy(s => (s.WeekNumber, s.DayOfWeek, s.StartTime?.Hours, s.StartTime?.Minutes, s.ShiftType))
            .Select(g => g.First())
            .OrderBy(s => s.WeekNumber)
            .ThenBy(s => ((int)s.DayOfWeek - (int)weekStartDay + 7) % 7)
            .ThenBy(s => s.StartTime ?? TimeSpan.Zero)
            .ToList();
    }

    private static GeminiRosterResult ParseRosterJson(string rawModelText)
    {
        var json = UnwrapJson(rawModelText);
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;

        DayOfWeek? detectedStartDay = null;
        if (root.TryGetProperty("startDayOfWeek", out var startDayEl))
        {
            var rawDay = startDayEl.GetString();
            if (!string.IsNullOrWhiteSpace(rawDay) && TryParseDay(rawDay, out var d))
                detectedStartDay = d;
        }

        DateTime? week1StartDate = null;
        if (root.TryGetProperty("week1StartDate", out var w1El) &&
            TryParseRosterDate(w1El.GetString(), out var w1Date))
        {
            week1StartDate = w1Date;
        }

        DateTime? week2StartDate = null;
        if (root.TryGetProperty("week2StartDate", out var w2El) &&
            TryParseRosterDate(w2El.GetString(), out var w2Date))
        {
            week2StartDate = w2Date;
        }

        var hasTwoWeeks = false;
        if (root.TryGetProperty("hasTwoWeeks", out var twoWeeksEl) && twoWeeksEl.ValueKind is JsonValueKind.True or JsonValueKind.False)
        {
            hasTwoWeeks = twoWeeksEl.GetBoolean();
        }

        var employees = new List<string>();
        if (root.TryGetProperty("employees", out var employeesEl) && employeesEl.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in employeesEl.EnumerateArray())
            {
                var name = EmployeeNameMatching.NormalizeRecognizedName(item.GetString());
                if (!string.IsNullOrWhiteSpace(name))
                    employees.Add(name);
            }
        }

        var shifts = new List<ParsedRosterEntry>();
        if (root.TryGetProperty("shifts", out var shiftsEl) && shiftsEl.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in shiftsEl.EnumerateArray())
            {
                var name = GetString(item, "employeeName", "employee", "name");
                var location = GetString(item, "location", "store", "site");
                var dayRaw = GetString(item, "dayOfWeek", "day", "weekday");
                var startRaw = GetString(item, "start", "startTime");
                var endRaw = GetString(item, "end", "endTime");
                var shiftType = GetString(item, "shiftType", "type", "period") ?? string.Empty;
                var dateRaw = GetString(item, "date", "shiftDate");

                var weekNumber = 1;
                if (item.TryGetProperty("weekNumber", out var wnEl))
                {
                    if (wnEl.ValueKind == JsonValueKind.Number)
                        weekNumber = wnEl.GetInt32();
                    else if (int.TryParse(wnEl.GetString(), out var wn))
                        weekNumber = wn;
                }

                if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(dayRaw) || !IsLikelyEmployeeName(name))
                    continue;

                if (!TryParseDay(dayRaw, out var day))
                    continue;

                var isPm = shiftType.Equals("PM", StringComparison.OrdinalIgnoreCase) ||
                           (startRaw != null && startRaw.Contains("PM", StringComparison.OrdinalIgnoreCase));
                var isAm = shiftType.Equals("AM", StringComparison.OrdinalIgnoreCase) ||
                           (startRaw != null && startRaw.Contains("AM", StringComparison.OrdinalIgnoreCase));

                var start = ParseTime(startRaw);
                if (start is null)
                {
                    if (startRaw != null && startRaw.Contains('*'))
                    {
                        start = isPm ? ShiftDefaults.TypicalPmStart : ShiftDefaults.TypicalAmStart;
                    }
                    else
                    {
                        continue;
                    }
                }

                // If shift is in PM section and time was parsed as < 12 (e.g. 5:00 -> 05:00), adjust to 17:00
                if (isPm && start.Value.Hours < 12)
                {
                    start = start.Value.Add(TimeSpan.FromHours(12));
                }

                var end = ParseTime(endRaw);
                if (end is not null && isPm && end.Value.Hours < 12)
                {
                    end = end.Value.Add(TimeSpan.FromHours(12));
                }

                // A late start with no finish is a stray header note, not a shift.
                // Rostered shifts with a printed End are kept whatever time they start.
                if (end is null && isPm && start.Value.Hours >= 19)
                    continue;

                var endFromRoster = end is not null;

                // If end time is not provided, provide reasonable default duration
                if (end is null)
                {
                    if (isPm || start.Value.Hours >= 16)
                        shiftType = "PM";
                    else if (isAm || start.Value.Hours < 14)
                        shiftType = "AM";
                    end = start.Value.Add(ShiftDefaults.Duration);
                }

                if (string.IsNullOrWhiteSpace(shiftType))
                {
                    shiftType = start.Value.Hours >= 15 ? "PM" : "AM";
                }

                DateTime? specificDate = null;
                if (!string.IsNullOrWhiteSpace(dateRaw) && TryParseRosterDate(dateRaw, out var sDate))
                {
                    specificDate = sDate;
                }

                if (weekNumber > 1)
                    hasTwoWeeks = true;

                var employeeName = EmployeeNameMatching.NormalizeRecognizedName(name);
                if (string.IsNullOrWhiteSpace(employeeName))
                    continue;

                shifts.Add(new ParsedRosterEntry
                {
                    EmployeeName = employeeName,
                    Location = location?.Trim() ?? string.Empty,
                    DayOfWeek = day,
                    StartTime = start,
                    EndTime = end,
                    WeekNumber = weekNumber,
                    ShiftType = shiftType,
                    SpecificDate = specificDate,
                    IsEndEstimated = !endFromRoster
                });

                if (!employees.Any(e => NamesEqual(e, employeeName)))
                    employees.Add(employeeName);
            }
        }

        var listedShifts = shifts.ToList();
        shifts.Clear();
        AppendGridShifts(root, shifts, employees, ref hasTwoWeeks, week1StartDate, week2StartDate, detectedStartDay);
        if (shifts.Count == 0)
            shifts.AddRange(listedShifts);

        shifts = DeduplicateRosterShifts(shifts);

        if (detectedStartDay is null && shifts.Count > 0)
        {
            detectedStartDay = shifts[0].DayOfWeek;
        }

        if (week1StartDate is null)
        {
            var w1Dates = shifts.Where(s => s.WeekNumber == 1 && s.SpecificDate.HasValue).Select(s => s.SpecificDate!.Value).ToList();
            if (w1Dates.Count > 0)
                week1StartDate = w1Dates.Min();
        }

        if (week2StartDate is null)
        {
            var w2Dates = shifts.Where(s => s.WeekNumber == 2 && s.SpecificDate.HasValue).Select(s => s.SpecificDate!.Value).ToList();
            if (w2Dates.Count > 0)
                week2StartDate = w2Dates.Min();
        }

        return new GeminiRosterResult
        {
            EmployeeNames = employees
                .Where(IsLikelyEmployeeName)
                .GroupBy(n => EmployeeNameMatching.FirstNameKey(n))
                .Select(g => g.Aggregate(EmployeeNameMatching.PreferCanonical)!)
                .OrderBy(n => n, StringComparer.OrdinalIgnoreCase)
                .ToList(),
            Shifts = shifts,
            DetectedStartDay = detectedStartDay,
            Week1StartDate = week1StartDate,
            Week2StartDate = week2StartDate,
            HasTwoWeeks = hasTwoWeeks
        };
    }

    private static void AppendGridShifts(
        JsonElement root,
        List<ParsedRosterEntry> shifts,
        List<string> employees,
        ref bool hasTwoWeeks,
        DateTime? week1StartDate,
        DateTime? week2StartDate,
        DayOfWeek? detectedStartDay)
    {
        var startDay = detectedStartDay ?? WeekConfig.StartDay;
        var days = Enumerable.Range(0, 7)
            .Select(i => (DayOfWeek)(((int)startDay + i) % 7))
            .ToArray();

        var week1Dates = ReadDateArray(root, "week1Dates", week1StartDate);
        var week2Dates = ReadDateArray(root, "week2Dates", week2StartDate);

        var gridShifts = new List<ParsedRosterEntry>();
        AppendSectionRows(root, "amRows", "AM", days, week1Dates, week2Dates, gridShifts, employees, ref hasTwoWeeks);
        AppendSectionRows(root, "pmRows", "PM", days, week1Dates, week2Dates, gridShifts, employees, ref hasTwoWeeks);

        if (gridShifts.Count == 0)
            return;

        // Grid reading is more reliable for this paper roster; keep both and dedupe later.
        shifts.AddRange(gridShifts);
    }

    private static void AppendSectionRows(
        JsonElement root,
        string propertyName,
        string shiftType,
        DayOfWeek[] days,
        DateTime?[] week1Dates,
        DateTime?[] week2Dates,
        List<ParsedRosterEntry> shifts,
        List<string> employees,
        ref bool hasTwoWeeks)
    {
        if (!root.TryGetProperty(propertyName, out var rowsEl) || rowsEl.ValueKind != JsonValueKind.Array)
            return;

        var isPm = shiftType.Equals("PM", StringComparison.OrdinalIgnoreCase);

        foreach (var row in rowsEl.EnumerateArray())
        {
            var rawName = GetString(row, "employeeName", "employee", "name");
            var name = EmployeeNameMatching.NormalizeRecognizedName(rawName);
            if (!IsLikelyEmployeeName(name))
                continue;

            if (!employees.Any(e => NamesEqual(e, name)))
                employees.Add(name);

            AppendWeekCells(row, "week1", 1, name, shiftType, isPm, days, week1Dates, shifts, ref hasTwoWeeks);
            AppendWeekCells(row, "week2", 2, name, shiftType, isPm, days, week2Dates, shifts, ref hasTwoWeeks);
        }
    }

    private static void AppendWeekCells(
        JsonElement row,
        string propertyName,
        int weekNumber,
        string employeeName,
        string shiftType,
        bool isPm,
        DayOfWeek[] days,
        DateTime?[] dates,
        List<ParsedRosterEntry> shifts,
        ref bool hasTwoWeeks)
    {
        var cells = ReadCellArray(row, propertyName);
        if (cells.Count == 0)
            return;

        if (weekNumber > 1)
            hasTwoWeeks = true;

        for (var i = 0; i < Math.Min(7, cells.Count); i++)
        {
            if (!TryParseGridCell(cells[i], isPm, out var start))
                continue;

            shifts.Add(new ParsedRosterEntry
            {
                EmployeeName = employeeName,
                DayOfWeek = days[i],
                StartTime = start,
                EndTime = start.Add(ShiftDefaults.Duration),
                WeekNumber = weekNumber,
                ShiftType = shiftType,
                SpecificDate = i < dates.Length ? dates[i] : null,
                IsEndEstimated = true
            });
        }
    }

    private static bool TryParseGridCell(string raw, bool isPm, out TimeSpan start)
    {
        start = default;
        if (IsOffCell(raw))
            return false;

        if (IsAsteriskCell(raw))
        {
            start = isPm ? ShiftDefaults.TypicalPmStart : ShiftDefaults.TypicalAmStart;
            return true;
        }

        var parsed = ParseTime(raw);
        if (parsed is null)
            return false;

        start = parsed.Value;
        if (isPm && start.Hours < 12)
            start = start.Add(TimeSpan.FromHours(12));

        if (!isPm && start.Hours is < 8 or >= 15)
            return false;
        if (isPm && (start.Hours < 15 || start.Hours >= 19))
            return false;

        return true;
    }

    private static List<string> ReadCellArray(JsonElement row, string propertyName)
    {
        if (!row.TryGetProperty(propertyName, out var el) || el.ValueKind != JsonValueKind.Array)
            return [];

        var list = new List<string>();
        foreach (var item in el.EnumerateArray())
        {
            list.Add(item.ValueKind switch
            {
                JsonValueKind.String => item.GetString() ?? string.Empty,
                JsonValueKind.Null => string.Empty,
                _ => item.ToString()
            });
        }

        while (list.Count < 7)
            list.Add("OFF");

        return list;
    }

    private static DateTime?[] ReadDateArray(JsonElement root, string propertyName, DateTime? weekStart)
    {
        var dates = new DateTime?[7];
        if (root.TryGetProperty(propertyName, out var el) && el.ValueKind == JsonValueKind.Array)
        {
            var i = 0;
            foreach (var item in el.EnumerateArray())
            {
                if (i >= 7) break;
                if (item.ValueKind == JsonValueKind.String && TryParseRosterDate(item.GetString(), out var date))
                    dates[i] = date.Date;
                i++;
            }
        }

        if (weekStart.HasValue)
        {
            for (var i = 0; i < 7; i++)
            {
                if (!dates[i].HasValue)
                    dates[i] = weekStart.Value.Date.AddDays(i);
            }
        }

        return dates;
    }

    private static List<ParsedRosterEntry> DeduplicateRosterShifts(List<ParsedRosterEntry> shifts) =>
        shifts
            .Where(s => IsLikelyEmployeeName(s.EmployeeName) && s.StartTime.HasValue)
            .GroupBy(s => (
                NormalizeName(s.EmployeeName),
                s.WeekNumber,
                s.DayOfWeek,
                s.ShiftType.ToUpperInvariant(),
                s.StartTime?.Hours,
                s.StartTime?.Minutes))
            .Select(g => g.First())
            .ToList();

    private static bool IsOffCell(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return true;

        var value = raw.Trim();
        return value.Equals("OFF", StringComparison.OrdinalIgnoreCase)
               || value.Equals("REST", StringComparison.OrdinalIgnoreCase)
               || value.Equals("RDO", StringComparison.OrdinalIgnoreCase)
               || value.Equals("GREY", StringComparison.OrdinalIgnoreCase)
               || value.Equals("SHADED", StringComparison.OrdinalIgnoreCase)
               || value.Equals("BLANK", StringComparison.OrdinalIgnoreCase)
               || value is "-" or "/" or "—" or "–";
    }

    private static bool IsAsteriskCell(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return false;

        var value = raw.Trim();
        return value.Contains('*')
               || value.Equals("star", StringComparison.OrdinalIgnoreCase)
               || value.Equals("duty", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsLikelyEmployeeName(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return false;

        var value = raw.Trim();
        if (value.Length is < 2 or > 24)
            return false;

        string[] blocked =
        [
            "DATE", "AM", "PM", "NOTE", "NAME", "TIME", "OFF", "REST", "START", "END",
            "FRI", "SAT", "SUN", "MON", "TUE", "WED", "THU",
            "FRIDAY", "SATURDAY", "SUNDAY", "MONDAY", "TUESDAY", "WEDNESDAY", "THURSDAY"
        ];
        if (blocked.Any(b => value.Equals(b, StringComparison.OrdinalIgnoreCase)))
            return false;
        if (value.Contains("unwell", StringComparison.OrdinalIgnoreCase) ||
            value.Contains("sick", StringComparison.OrdinalIgnoreCase))
            return false;

        return value.Count(char.IsLetter) >= 2;
    }

    private static bool NamesEqual(string? left, string? right) =>
        EmployeeNameMatching.Matches(left, right);

    private static string ExtractModelText(string responseText)
    {
        using var doc = JsonDocument.Parse(responseText);
        var root = doc.RootElement;
        if (!root.TryGetProperty("candidates", out var candidates) || candidates.GetArrayLength() == 0)
            throw new InvalidOperationException("Gemini 未返回识别结果，请换一张更清晰的截图重试。");

        var content = candidates[0].GetProperty("content");
        if (!content.TryGetProperty("parts", out var parts) || parts.GetArrayLength() == 0)
            throw new InvalidOperationException("Gemini 返回内容为空。");

        var sb = new StringBuilder();
        foreach (var part in parts.EnumerateArray())
        {
            if (part.TryGetProperty("text", out var text))
                sb.Append(text.GetString());
        }

        var result = sb.ToString().Trim();
        if (string.IsNullOrWhiteSpace(result))
            throw new InvalidOperationException("Gemini 返回文本为空。");

        return result;
    }

    private static string UnwrapJson(string raw)
    {
        var text = raw.Trim();
        if (text.StartsWith("```", StringComparison.Ordinal))
        {
            var firstNl = text.IndexOf('\n');
            if (firstNl > 0)
                text = text[(firstNl + 1)..];
            var fence = text.LastIndexOf("```", StringComparison.Ordinal);
            if (fence >= 0)
                text = text[..fence];
            text = text.Trim();
        }

        var start = text.IndexOf('{');
        var end = text.LastIndexOf('}');
        if (start >= 0 && end > start)
            return text[start..(end + 1)];

        throw new InvalidOperationException("无法解析 Gemini 返回的 JSON。");
    }

    private static string? TryExtractGeminiError(string responseText)
    {
        try
        {
            using var doc = JsonDocument.Parse(responseText);
            if (doc.RootElement.TryGetProperty("error", out var error) &&
                error.TryGetProperty("message", out var message))
            {
                var msg = message.GetString();
                if (string.IsNullOrWhiteSpace(msg))
                    return null;

                if (msg.Contains("API key", StringComparison.OrdinalIgnoreCase))
                    return "API Key 无效，请到设置中重新填写。";

                return $"Gemini 错误：{msg}";
            }
        }
        catch
        {
            // ignore parse errors
        }

        return null;
    }

    private static string? GetString(JsonElement element, params string[] names)
    {
        foreach (var name in names)
        {
            if (element.TryGetProperty(name, out var prop) && prop.ValueKind == JsonValueKind.String)
                return prop.GetString();
        }

        return null;
    }

    private static bool TryParseDay(string raw, out DayOfWeek day)
    {
        if (DayMap.TryGetValue(raw.Trim(), out day))
            return true;

        return Enum.TryParse(raw.Trim(), true, out day);
    }

    private static ClockStamp ParseClockStamp(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return default;

        var text = raw.Trim().Replace('：', ':');
        var compact = Regex.Replace(text, @"\s+", string.Empty);

        foreach (var candidate in new[] { text, compact })
        {
            var match = Regex.Match(
                candidate,
                // (?<![\d:]) stops "9:00:00 AM" being read from the middle as "00:00 AM" (= 00:00 / 12:00);
                // (?::\d{2})? accepts the optional seconds Excel-style rosters show.
                @"(?:(?<day>\d{1,2})?(?<wd>Monday|Tuesday|Wednesday|Thursday|Friday|Saturday|Sunday|Mon|Tue|Wed|Thu|Fri|Sat|Sun|Mo|Tu|We|Th|Fr|Sa|Su))?(?<![\d:])(?<h>\d{1,2})[:.](?<m>\d{2})(?::\d{2})?\s*(?<ap>[AaPp])\.?\s*[Mm]?",
                RegexOptions.IgnoreCase);
            if (!match.Success)
                continue;

            var hour = int.Parse(match.Groups["h"].Value, CultureInfo.InvariantCulture);
            var minute = int.Parse(match.Groups["m"].Value, CultureInfo.InvariantCulture);
            var isPm = match.Groups["ap"].Value.StartsWith("P", StringComparison.OrdinalIgnoreCase);
            if (isPm && hour < 12) hour += 12;
            if (!isPm && hour == 12) hour = 0;
            if (hour is < 0 or >= 24 || minute is < 0 or >= 60)
                continue;

            DayOfWeek? weekday = null;
            if (match.Groups["wd"].Success && TryParseDay(match.Groups["wd"].Value, out var d))
                weekday = d;

            int? monthNumber = null;
            if (match.Groups["day"].Success &&
                match.Groups["wd"].Success &&
                int.TryParse(match.Groups["day"].Value, out var prefix) &&
                prefix is >= 1 and <= 12)
            {
                monthNumber = prefix;
            }

            return new ClockStamp(new TimeSpan(hour, minute, 0), weekday, monthNumber, isPm);
        }

        return new ClockStamp(null, null, null, null);
    }

    private readonly record struct ClockStamp(TimeSpan? Time, DayOfWeek? Weekday, int? MonthNumber, bool? IsPm);

    private static TimeSpan? ParseTime(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return null;

        var text = raw.Trim()
            .Replace('：', ':')
            .Replace('．', '.')
            .Replace('。', '.');
        text = Regex.Replace(text, @"\s+", " ").Trim();

        if (IsOffCell(text) || IsAsteriskCell(text))
            return null;

        var stamped = ParseClockStamp(text);
        if (stamped.Time.HasValue)
            return stamped.Time;

        text = Regex.Replace(text, @"(?<=\d)[oO](?=\d|$)|(?<=^|[:\s.\-])[oO](?=\d)", "0");

        var amPm = Regex.Match(text, @"^(\d{1,2})[:.\s\-]+(\d{2})(?::\d{2})?\s*([AaPp])\.?\s*[Mm]?\.?$");
        if (amPm.Success)
        {
            var hour = int.Parse(amPm.Groups[1].Value, CultureInfo.InvariantCulture);
            var minute = int.Parse(amPm.Groups[2].Value, CultureInfo.InvariantCulture);
            var isPm = amPm.Groups[3].Value.StartsWith("P", StringComparison.OrdinalIgnoreCase);
            if (isPm && hour < 12) hour += 12;
            if (!isPm && hour == 12) hour = 0;
            if (hour is >= 0 and < 24 && minute is >= 0 and < 60)
                return new TimeSpan(hour, minute, 0);
        }

        var loose = Regex.Match(text, @"^(\d{1,2})[:.\s\-]+(\d{2})$");
        if (loose.Success)
        {
            var hour = int.Parse(loose.Groups[1].Value, CultureInfo.InvariantCulture);
            var minute = int.Parse(loose.Groups[2].Value, CultureInfo.InvariantCulture);
            if (hour is >= 0 and < 24 && minute is >= 0 and < 60)
                return new TimeSpan(hour, minute, 0);
        }

        var compact = Regex.Match(text, @"^(\d{3,4})$");
        if (compact.Success)
        {
            var digits = compact.Groups[1].Value;
            var hour = digits.Length == 3
                ? int.Parse(digits[..1], CultureInfo.InvariantCulture)
                : int.Parse(digits[..2], CultureInfo.InvariantCulture);
            var minute = int.Parse(digits[^2..], CultureInfo.InvariantCulture);
            if (hour is >= 0 and < 24 && minute is >= 0 and < 60)
                return new TimeSpan(hour, minute, 0);
        }

        if (TimeSpan.TryParse(text, CultureInfo.InvariantCulture, out var ts))
            return new TimeSpan(ts.Hours, ts.Minutes, 0);

        var parts = text.Split(':');
        if (parts.Length >= 2 &&
            int.TryParse(parts[0], out var h) &&
            int.TryParse(parts[1], out var m) &&
            h is >= 0 and < 24 && m is >= 0 and < 60)
        {
            return new TimeSpan(h, m, 0);
        }

        return null;
    }

    private static string DetectMimeType(byte[] bytes)
    {
        if (bytes.Length >= 3 && bytes[0] == 0xFF && bytes[1] == 0xD8 && bytes[2] == 0xFF)
            return "image/jpeg";
        if (bytes.Length >= 8 && bytes[0] == 0x89 && bytes[1] == 0x50 && bytes[2] == 0x4E && bytes[3] == 0x47)
            return "image/png";
        if (bytes.Length >= 6 && bytes[0] == 0x47 && bytes[1] == 0x49 && bytes[2] == 0x46)
            return "image/gif";
        if (bytes.Length >= 12 && bytes[0] == 0x52 && bytes[1] == 0x49 && bytes[2] == 0x46 && bytes[3] == 0x46)
            return "image/webp";
        return "image/jpeg";
    }

    private static string NormalizeName(string value) =>
        Regex.Replace(value.Trim(), @"\s+", string.Empty);

    private static bool TryParseRosterDate(string? raw, out DateTime date)
    {
        date = default;
        if (string.IsNullOrWhiteSpace(raw))
            return false;

        raw = raw.Trim();
        string[] formats =
        [
            "yyyy-MM-dd",
            "d-MMM-yy",
            "dd-MMM-yy",
            "d-MMM-yyyy",
            "dd-MMM-yyyy",
            "d-MMMM-yy",
            "dd-MMMM-yyyy",
            "d MMM yy",
            "dd MMM yy",
            "d MMM yyyy",
            "dd MMM yyyy",
            "d MMMM yy",
            "d MMMM yyyy",
            "dd/MM/yyyy",
            "dd/MM/yy",
            "yyyy/MM/dd",
            "d/M/yyyy",
            "d/M/yy",
            "M/d/yyyy"
        ];

        if (DateTime.TryParseExact(raw, formats, CultureInfo.InvariantCulture, DateTimeStyles.None, out date))
            return true;

        if (DateTime.TryParse(raw, CultureInfo.InvariantCulture, DateTimeStyles.None, out date))
            return true;

        return false;
    }
}
