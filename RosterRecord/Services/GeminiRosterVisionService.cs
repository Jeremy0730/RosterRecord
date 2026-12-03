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

public class GeminiPunchResult
{
    public List<string> EmployeeNames { get; set; } = [];
    public List<ParsedPunchRecord> Records { get; set; } = [];
    public string RawText { get; set; } = string.Empty;
    public DateTime? CardWeekStart { get; set; }
    public DateTime? CardWeekEnd { get; set; }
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
            You are reading a PHOTO of a printed kitchen staff roster on paper.
            The paper may be wrinkled, photographed at an angle, held by magnets, or have a crease down the middle. Mentally flatten the grid before reading.

            PHYSICAL LAYOUT (this workplace always uses this form):
            - TWO week tables side-by-side. LEFT = Week 1, RIGHT = Week 2.
            - Header row: FRI SAT SUN MON TUE WED THU (week starts Friday).
            - Date row immediately under the days, like 25-Sep-26. Year '26' = 2026.
            - TOP block labelled AM = lunch. Printed start times: 10:00, 10:30, 10:45.
            - BOTTOM block labelled PM = dinner. Printed start times: 5:00, 5:30, 5:45, 6:00
              which MUST be stored as 24-hour 17:00, 17:30, 17:45, 18:00.
            - Employee names are printed ONLY in the far-left column of Week 1 (AM block and again in the PM block).
              Week 2 has NO names. Each Week-2 row is the SAME employee as the same horizontal row on the left. Trace the grid line straight across.
            - Blank spacer rows between AM and PM are NOT employees.
            - Names: output FIRST NAME ONLY (one word). Drop last names and suffixes. "Alisa AI" → "Alisa". Ali and Alisa are DIFFERENT people.

            HOW TO READ EVERY CELL:
            1. First read ALL names in the left column of AM, then ALL names in the left column of PM. Typical names: William, Ali, Tresna, Alisa, Sunny, Ken.
            2. For each named row, read 7 Week-1 cells then 7 Week-2 cells, left-to-right, staying inside that row's horizontal lines.
            3. Cell values:
               - Printed or handwritten start time → that is the START (end = start + 4 hours, do not invent a finish time).
               - Grey / shaded / filled cell → OFF.
               - Completely empty cell → OFF.
               - Asterisk "*" → ON DUTY. AM default 10:00, PM default 17:00.
            4. HANDWRITING (very important):
               - Pen times are real shifts. Common form: "6:00" written as "6 00", "6.00", "6.0", or "600" in the PM rows (especially Alisa).
               - A row may be blank/OFF for some days and handwritten on others. Keep those times on THAT row only. Never give them to the employee above or below.
            5. IGNORE:
               - Footer text ("Note: If you're unwell / sick...").
               - Header graffiti such as "7:30pm" on a day column. That is a shop note, NOT a staff start time. Do not create a 19:30 shift from it.
               - The printed word DATE, AM, PM.

            Output ONLY JSON. Prefer the grid (it is more accurate than a flat shift list). Each week array MUST have exactly 7 strings.
            Use 24-hour HH:mm for working cells, "OFF" for off/grey/blank, "*" for asterisk.

            {
              "startDayOfWeek": "Friday",
              "week1StartDate": "2026-09-25",
              "week2StartDate": "2026-10-02",
              "hasTwoWeeks": true,
              "week1Dates": ["2026-09-25","2026-09-26","2026-09-27","2026-09-28","2026-09-29","2026-09-30","2026-10-01"],
              "week2Dates": ["2026-10-02","2026-10-03","2026-10-04","2026-10-05","2026-10-06","2026-10-07","2026-10-08"],
              "employees": ["William","Ali","Tresna","Alisa","Ken","Sunny"],
              "amRows": [
                {
                  "employeeName": "William",
                  "week1": ["OFF","OFF","OFF","OFF","10:00","10:00","10:00"],
                  "week2": ["10:30","OFF","OFF","OFF","10:00","10:30","10:00"]
                }
              ],
              "pmRows": [
                {
                  "employeeName": "Alisa",
                  "week1": ["18:00","18:00","OFF","OFF","18:00","18:00","18:00"],
                  "week2": ["17:45","17:45","OFF","OFF","18:00","18:00","18:00"]
                },
                {
                  "employeeName": "William",
                  "week1": ["*","*","*","*","*","*","*"],
                  "week2": ["*","*","*","*","*","*","*"]
                }
              ],
              "shifts": []
            }

            The amRows / pmRows example above is FORMAT ONLY. Read the actual photo; do not copy those sample times.
            If you also fill "shifts", each item needs employeeName, weekNumber, dayOfWeek, shiftType, start, end, date.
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

    public async Task<GeminiPunchResult> RecognizePunchAsync(
        byte[] imageBytes,
        string apiKey,
        string? preferredModel = null,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(apiKey))
            throw new InvalidOperationException("请先在设置中填写 Gemini API Key。");

        if (imageBytes.Length == 0)
            throw new InvalidOperationException("图片为空，请重新选择打卡截图。");

        var prompt = """
            You are reading a PHOTO of a paper kitchen TIME CARD (Acroprint-style), often in a wall rack or held in a hand.
            The photo may crop the top or the punch table. Read EVERYTHING that is visible.

            CARD HEADER (often handwritten at the TOP — many photos crop this, look carefully):
            - Employee name: FIRST NAME ONLY (one word). "Steven May" → "Steven", "Alisa AI" → "Alisa". Drop last names/suffixes.
            - Pay-week DATE RANGE, e.g. "18 Sep - 24 Sep 26", "25 Sep - 01 Oct 26", "18-Sep-26 to 24-Sep-26".
              Year '26' = 2026. This range is the ONLY reliable calendar for the card.
            - Department such as Dining. Ignore it for punches.
            - Printed 3-digit card/slot numbers (045, 049, 050, 051) are NOT dates.

            HOW TO DATE EACH ROW:
            Date = the unique day inside cardWeekStart..cardWeekEnd whose weekday matches the stamp.
            Kitchen weeks are usually Friday→Thursday (e.g. 18 Sep Fri through 24 Sep Thu).
            Fr=Friday, Sa=Saturday, Su=Sunday, Mo=Monday, Tu=Tuesday, We=Wednesday, Th=Thursday.
            Example: range 25 Sep 2026 – 1 Oct 2026, stamp "Fr 10:43A" → 2026-09-25.

            MACHINE STAMPS (jammed, no spaces):
            IN: "09Fr10:43A", "Fr10:43A", "Sa5:55P", "Tu10:41A", "We10:42A", "We5:42P"
            OUT: "Fr 2:45P", "Fr10:00P", "Sa 9:34P", "Tu 2:07P", "We 2:06P", "We 9:08P"
            A=AM, P=PM → 24-hour: 10:43A=10:43, 2:45P=14:45, 5:55P=17:55, 10:00P=22:00.
            The leading "09" in "09Fr10:43A" is NOT the 9th of the month and is NOT used for dating. Ignore it.

            TABLE: START/IN, STOP/OUT, WORKED HOURS, ACCUMULATED TOTAL, COMMENTS.
            WORKED HOURS / TOTAL such as 4:02, 3:39, 7:41, 17:57 are durations in h:mm
            (4 hours 2 minutes), NEVER clock times and NEVER decimal hours like 4.02.
            Ignore Overtime, tax boxes, Gross, Net.

            HANDWRITING: red/pen IN such as "6.00" = 18:00 when OUT is a P time. Red "4.00" under hours is duration.

            Each row is one shift. Same weekday twice = lunch AM then dinner PM.
            Extra / last-minute shifts still go in the JSON — they are real work.

            Return ONLY JSON:
            {
              "employees": ["Steven"],
              "cardWeekStart": "2026-09-18",
              "cardWeekEnd": "2026-09-24",
              "records": [
                {
                  "employeeName": "Steven",
                  "weekday": "Friday",
                  "date": "2026-09-18",
                  "shiftType": "AM",
                  "clockIn": "10:43",
                  "clockOut": "14:45"
                }
              ]
            }
            Sample values are FORMAT only. Read the photo. Skip blank rows.
            Always output weekday. Output date when the header range is visible; otherwise weekday still required.
            """;

        var rawModelText = await GenerateJsonFromImageAsync(prompt, imageBytes, apiKey, preferredModel, ct);
        var parsed = ParsePunchJson(rawModelText);
        parsed.RawText = rawModelText;
        return parsed;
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

                // Header notes like "7:30pm" are not staff start times.
                if (isPm && start.Value.Hours >= 19)
                    continue;

                var end = ParseTime(endRaw);
                if (end is not null && isPm && end.Value.Hours < 12)
                {
                    end = end.Value.Add(TimeSpan.FromHours(12));
                }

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
                    IsEndEstimated = true,
                    IsClockAdjusted = false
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
                IsEndEstimated = true,
                IsClockAdjusted = false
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
            "DATE", "AM", "PM", "NOTE", "NAME", "TIME", "OFF", "REST",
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

    private static GeminiPunchResult ParsePunchJson(string rawModelText)
    {
        var json = UnwrapJson(rawModelText);
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;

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

        var records = new List<ParsedPunchRecord>();
        int? cardMonth = ReadOptionalMonth(root, "cardMonth", "month");
        var cardWeekStart = ReadDateProperty(root, "cardWeekStart", "weekStart", "periodStart", "startDate");
        var cardWeekEnd = ReadDateProperty(root, "cardWeekEnd", "weekEnd", "periodEnd", "endDate");
        if ((!cardWeekStart.HasValue || !cardWeekEnd.HasValue) &&
            TryExtractPeriodFromText(rawModelText, out var extractedStart, out var extractedEnd))
        {
            cardWeekStart ??= extractedStart;
            cardWeekEnd ??= extractedEnd;
        }

        if (cardWeekStart.HasValue && !cardWeekEnd.HasValue)
            cardWeekEnd = cardWeekStart.Value.AddDays(6);
        if (cardWeekEnd.HasValue && !cardWeekStart.HasValue)
            cardWeekStart = cardWeekEnd.Value.AddDays(-6);

        if (root.TryGetProperty("records", out var recordsEl) && recordsEl.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in recordsEl.EnumerateArray())
            {
                var name = GetString(item, "employeeName", "employee", "name") ?? string.Empty;
                var dateRaw = GetString(item, "date", "workDate", "shiftDate");
                var clockInRaw = GetString(item, "clockIn", "clock_in", "in", "start", "startTime");
                var clockOutRaw = GetString(item, "clockOut", "clock_out", "out", "end", "endTime");
                var shiftType = GetString(item, "shiftType", "type", "period") ?? string.Empty;
                var weekdayRaw = GetString(item, "weekday", "dayOfWeek", "day");

                var stampIn = ParseClockStamp(clockInRaw);
                var stampOut = ParseClockStamp(clockOutRaw);

                int? month = ReadOptionalMonth(item, "month", "monthNumber")
                             ?? stampIn.MonthNumber
                             ?? stampOut.MonthNumber
                             ?? cardMonth;
                cardMonth ??= month;

                DayOfWeek? weekday = null;
                if (!string.IsNullOrWhiteSpace(weekdayRaw) && TryParseDay(weekdayRaw, out var parsedDay))
                    weekday = parsedDay;
                weekday ??= stampIn.Weekday ?? stampOut.Weekday;

                DateTime date = default;
                var hasDate = !string.IsNullOrWhiteSpace(dateRaw) && TryParseRosterDate(dateRaw, out date);
                if (hasDate && month is >= 1 and <= 12 && !cardWeekStart.HasValue)
                {
                    // Reject dates invented from the stamp prefix as a day-of-month (09Fr → 2026-10-09).
                    if (date.Day == month.Value && date.Month != month.Value)
                        hasDate = false;
                    else if (date.Month != month.Value)
                        hasDate = false;
                }

                if (weekday.HasValue && cardWeekStart.HasValue)
                {
                    var fromPeriod = PunchRecordService.DateInPeriod(
                        cardWeekStart.Value,
                        cardWeekEnd ?? cardWeekStart.Value.AddDays(6),
                        weekday.Value);
                    if (fromPeriod.HasValue)
                    {
                        date = fromPeriod.Value;
                        hasDate = true;
                    }
                }
                else if (hasDate && weekday.HasValue && date.DayOfWeek != weekday.Value)
                {
                    hasDate = false;
                }

                var isPm = shiftType.Equals("PM", StringComparison.OrdinalIgnoreCase)
                           || stampIn.IsPm == true
                           || stampOut.IsPm == true;

                var isAm = shiftType.Equals("AM", StringComparison.OrdinalIgnoreCase)
                           || stampIn.IsPm == false;

                var clockIn = stampIn.Time ?? ParseTime(clockInRaw);
                var clockOut = stampOut.Time ?? ParseTime(clockOutRaw);
                if (clockOut is null)
                    continue;

                weekday ??= stampIn.Weekday ?? stampOut.Weekday;
                if (!hasDate && weekday is null)
                    continue;

                if (clockIn is not null && clockOut.Value.Hours >= 20 && clockIn.Value.Hours is >= 5 and <= 8)
                {
                    isPm = true;
                    shiftType = "PM";
                    clockIn = clockIn.Value.Hours < 12
                        ? clockIn.Value.Add(TimeSpan.FromHours(12))
                        : clockIn;
                }

                if (isPm && clockIn is not null && clockIn.Value.Hours < 12)
                    clockIn = clockIn.Value.Add(TimeSpan.FromHours(12));
                if ((isPm || stampOut.IsPm == true) && clockOut.Value.Hours < 12)
                    clockOut = clockOut.Value.Add(TimeSpan.FromHours(12));

                if (clockIn is not null && clockOut <= clockIn && clockOut.Value.Hours < 12)
                    clockOut = clockOut.Value.Add(TimeSpan.FromHours(12));

                if (string.IsNullOrWhiteSpace(shiftType))
                {
                    var hint = clockIn ?? clockOut.Value;
                    if (isPm || hint.Hours >= 16)
                        shiftType = "PM";
                    else if (isAm || hint.Hours < 14)
                        shiftType = "AM";
                }

                var employeeName = EmployeeNameMatching.NormalizeRecognizedName(name);
                records.Add(new ParsedPunchRecord
                {
                    EmployeeName = employeeName,
                    Date = hasDate ? date.Date : default,
                    Weekday = weekday ?? (hasDate ? date.DayOfWeek : null),
                    MonthNumber = month ?? (hasDate ? date.Month : cardWeekStart?.Month),
                    PeriodStart = cardWeekStart,
                    PeriodEnd = cardWeekEnd,
                    ClockIn = clockIn,
                    ClockOut = clockOut,
                    ShiftType = shiftType
                });

                if (!string.IsNullOrWhiteSpace(employeeName) &&
                    !employees.Any(e => NamesEqual(e, employeeName)))
                {
                    employees.Add(employeeName);
                }
            }
        }

        return new GeminiPunchResult
        {
            EmployeeNames = employees
                .Where(n => !string.IsNullOrWhiteSpace(n))
                .GroupBy(n => EmployeeNameMatching.FirstNameKey(n))
                .Select(g => g.Aggregate(EmployeeNameMatching.PreferCanonical)!)
                .OrderBy(n => n, StringComparer.OrdinalIgnoreCase)
                .ToList(),
            Records = records,
            CardWeekStart = cardWeekStart,
            CardWeekEnd = cardWeekEnd
        };
    }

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

    private static DateTime? ReadDateProperty(JsonElement element, params string[] names)
    {
        foreach (var name in names)
        {
            if (!element.TryGetProperty(name, out var el) || el.ValueKind != JsonValueKind.String)
                continue;
            if (TryParseRosterDate(el.GetString(), out var date))
                return date.Date;
        }

        return null;
    }

    private static bool TryExtractPeriodFromText(string raw, out DateTime start, out DateTime end)
    {
        start = default;
        end = default;
        if (string.IsNullOrWhiteSpace(raw))
            return false;

        var match = Regex.Match(
            raw,
            @"(?<a>\d{1,2}\s*[A-Za-z]{3,9}\.?(?:\s*-?\s*\d{2,4})?)\s*(?:-|–|—|~|to)\s*(?<b>\d{1,2}\s*[A-Za-z]{3,9}\.?\s*-?\s*\d{2,4})",
            RegexOptions.IgnoreCase);
        if (!match.Success)
            return false;

        var left = match.Groups["a"].Value.Trim();
        var right = match.Groups["b"].Value.Trim();
        if (!TryParseRosterDate(right, out end))
            return false;

        if (!TryParseRosterDate(left, out start) &&
            !TryParseRosterDate($"{left} {end:yy}", out start) &&
            !TryParseRosterDate($"{left} {end:yyyy}", out start))
        {
            return false;
        }

        if (start.Year < 2000)
            start = new DateTime(end.Year, start.Month, start.Day);
        if (end < start)
            end = end.AddYears(1);

        return true;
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
                @"(?:(?<day>\d{1,2})?(?<wd>Monday|Tuesday|Wednesday|Thursday|Friday|Saturday|Sunday|Mon|Tue|Wed|Thu|Fri|Sat|Sun|Mo|Tu|We|Th|Fr|Sa|Su))?(?<h>\d{1,2})[:.](?<m>\d{2})\s*(?<ap>[AaPp])\.?\s*[Mm]?",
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

    private static int? ReadOptionalMonth(JsonElement element, params string[] names)
    {
        foreach (var name in names)
        {
            if (!element.TryGetProperty(name, out var el))
                continue;

            if (el.ValueKind == JsonValueKind.Number && el.TryGetInt32(out var n) && n is >= 1 and <= 12)
                return n;
            if (int.TryParse(el.GetString(), out var parsed) && parsed is >= 1 and <= 12)
                return parsed;
        }

        return null;
    }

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
