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
}

public class GeminiRosterVisionService
{
    public const string DefaultModelId = "gemini-3.1-flash-lite";
    private readonly HttpClient _httpClient;

    private static readonly Dictionary<string, DayOfWeek> DayMap = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Monday"] = DayOfWeek.Monday,
        ["Mon"] = DayOfWeek.Monday,
        ["周二"] = DayOfWeek.Tuesday,
        ["Tuesday"] = DayOfWeek.Tuesday,
        ["Tue"] = DayOfWeek.Tuesday,
        ["Wednesday"] = DayOfWeek.Wednesday,
        ["Wed"] = DayOfWeek.Wednesday,
        ["Thursday"] = DayOfWeek.Thursday,
        ["Thu"] = DayOfWeek.Thursday,
        ["Friday"] = DayOfWeek.Friday,
        ["Fri"] = DayOfWeek.Friday,
        ["Saturday"] = DayOfWeek.Saturday,
        ["Sat"] = DayOfWeek.Saturday,
        ["Sunday"] = DayOfWeek.Sunday,
        ["Sun"] = DayOfWeek.Sunday,
        ["周一"] = DayOfWeek.Monday,
        ["星期二"] = DayOfWeek.Tuesday,
        ["星期三"] = DayOfWeek.Wednesday,
        ["星期四"] = DayOfWeek.Thursday,
        ["星期五"] = DayOfWeek.Friday,
        ["星期六"] = DayOfWeek.Saturday,
        ["星期日"] = DayOfWeek.Sunday,
        ["周日"] = DayOfWeek.Sunday,
    };

    public GeminiRosterVisionService(HttpClient httpClient)
    {
        _httpClient = httpClient;
        _httpClient.Timeout = TimeSpan.FromSeconds(180); // high-res image + thinking can be slow
    }

    public async Task<GeminiRosterResult> RecognizeAsync(
        byte[] imageBytes,
        string apiKey,
        string? modelId = null,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(apiKey))
            throw new InvalidOperationException("请先在设置中填写 Gemini API Key。");

        if (imageBytes.Length == 0)
            throw new InvalidOperationException("图片为空，请重新选择截图。");

        var model = string.IsNullOrWhiteSpace(modelId) ? DefaultModelId : modelId.Trim();
        var mimeType = DetectMimeType(imageBytes);
        var base64 = Convert.ToBase64String(imageBytes);

        var url = $"https://generativelanguage.googleapis.com/v1beta/models/{Uri.EscapeDataString(model)}:generateContent?key={Uri.EscapeDataString(apiKey.Trim())}";

        // First try with high image resolution + thinking; some models reject those fields,
        // so fall back to a plain request on 400.
        var (ok, status, responseText) = await PostAsync(url, BuildRequest(mimeType, base64, enhanced: true), ct);
        if (!ok && status == 400 && !IsApiKeyError(responseText))
            (ok, status, responseText) = await PostAsync(url, BuildRequest(mimeType, base64, enhanced: false), ct);

        if (!ok)
        {
            var message = TryExtractGeminiError(responseText)
                          ?? $"Gemini 请求失败（{status}）。请检查 API Key 与网络。";
            throw new InvalidOperationException(message);
        }

        var rawModelText = ExtractModelText(responseText);
        var parsed = ParseRosterJson(rawModelText);

        return new GeminiRosterResult
        {
            EmployeeNames = parsed.EmployeeNames,
            Shifts = parsed.Shifts,
            RawText = rawModelText
        };
    }

    /// <summary>Kitchen roster only lists start times; these fill the end when missing.</summary>
    public static readonly TimeSpan DefaultAmEnd = new(14, 30, 0);
    public static readonly TimeSpan DefaultPmEnd = new(21, 30, 0);

    private const string Prompt = """
        You are transcribing a PHOTO of a printed restaurant kitchen roster. Your only job is to
        copy what is printed in each cell. Do NOT guess, infer or fill in anything that is not printed.

        Typical layout (verify against the image):
        - The sheet may contain ONE or TWO weekly tables side by side (e.g. left = first week,
          right = second week). Treat every date column in every table.
        - Header: a weekday row (FRI SAT SUN MON TUE WED THU) and under it a date row such as
          "04-Dec-26" (= 4 December 2026, format DD-Mon-YY).
        - A small line under the dates (e.g. "7pm", "6.30pm") and a row of dots labelled "William"
          belong to the manager. IGNORE them.
        - The table is split into an "AM" block and a "PM" block. Each block lists staff names in the
          left column (e.g. BEN, ATI, Tresna, Alisa). The same names appear in both blocks.
        - A cell holds only a START time like "10:00", "10:30", "5:00", "5:45" (no am/pm, no end time).
        - Grey shaded cells = closed. Blank cells = not working. Do not output them.

        How to read reliably:
        1. First find every date column and its date.
        2. Then go block by block (AM, then PM) and name row by name row. Each name owns a band of
           roughly two thin printed lines; a time belongs to the name whose band it sits in, even if
           it is printed slightly lower than the name label.
        3. Inside one column the names are always in the same top-to-bottom order as the left
           column, and some names can be skipped. Times inside a column normally do not decrease
           from top to bottom – use this to double-check which row a time is in.
        4. Read every digit carefully: 10:00 vs 10:30 vs 10:45, 5:00 vs 5:30 vs 5:45.

        Output one item per non-empty time cell:
        - date: ISO yyyy-MM-dd from the column header (year "26" = 2026). Empty string if the
          roster has no dates.
        - weekday: English full weekday of that column (Monday..Sunday).
        - section: "AM" or "PM" (the block), or "" if the roster has no such blocks.
        - employeeName: the name exactly as printed in the left column.
        - start: the time exactly as printed (e.g. "5:30"). Keep am/pm only if printed.
        - end: the end time if one is printed in the cell, otherwise "".
        - location: printed location/site if the roster has one, otherwise "".
        """;

    private static object BuildRequest(string mimeType, string base64, bool enhanced)
    {
        var shiftSchema = new
        {
            type = "OBJECT",
            properties = new Dictionary<string, object>
            {
                ["date"] = new { type = "STRING" },
                ["weekday"] = new { type = "STRING" },
                ["section"] = new { type = "STRING" },
                ["employeeName"] = new { type = "STRING" },
                ["start"] = new { type = "STRING" },
                ["end"] = new { type = "STRING" },
                ["location"] = new { type = "STRING" },
            },
            required = new[] { "date", "weekday", "section", "employeeName", "start", "end", "location" },
            propertyOrdering = new[] { "date", "weekday", "section", "employeeName", "start", "end", "location" }
        };

        var schema = new
        {
            type = "OBJECT",
            properties = new Dictionary<string, object>
            {
                ["columns"] = new
                {
                    type = "ARRAY",
                    description = "Every date column found, left to right, as yyyy-MM-dd (or weekday if no date).",
                    items = new { type = "STRING" }
                },
                ["employees"] = new { type = "ARRAY", items = new { type = "STRING" } },
                ["shifts"] = new { type = "ARRAY", items = shiftSchema }
            },
            required = new[] { "columns", "employees", "shifts" },
            propertyOrdering = new[] { "columns", "employees", "shifts" }
        };

        var generationConfig = new Dictionary<string, object>
        {
            // Gemini 3 is tuned for the default temperature (1.0); low values can cause loops / worse reading.
            ["responseMimeType"] = "application/json",
            ["responseSchema"] = schema
        };

        if (enhanced)
        {
            // A phone photo of a whole A4 sheet has tiny digits; default resolution blurs 10:00 / 10:30.
            generationConfig["mediaResolution"] = "MEDIA_RESOLUTION_HIGH";
            // Let the model reason about grid alignment before answering.
            generationConfig["thinkingConfig"] = new { thinkingLevel = "high" };
        }

        return new
        {
            contents = new[]
            {
                new
                {
                    parts = new object[]
                    {
                        // Image first, then instructions (recommended ordering for vision prompts).
                        new { inline_data = new { mime_type = mimeType, data = base64 } },
                        new { text = Prompt }
                    }
                }
            },
            generationConfig
        };
    }

    private async Task<(bool Ok, int Status, string Body)> PostAsync(string url, object body, CancellationToken ct)
    {
        using var response = await _httpClient.PostAsJsonAsync(url, body, ct);
        var text = await response.Content.ReadAsStringAsync(ct);
        return (response.IsSuccessStatusCode, (int)response.StatusCode, text);
    }

    private static bool IsApiKeyError(string responseText) =>
        responseText.Contains("API key", StringComparison.OrdinalIgnoreCase);

    public List<ParsedRosterEntry> FilterForEmployee(IEnumerable<ParsedRosterEntry> shifts, string employeeName)
    {
        var target = NormalizeName(employeeName);
        return shifts
            .Where(s =>
            {
                var name = NormalizeName(s.EmployeeName);
                return name.Equals(target, StringComparison.OrdinalIgnoreCase)
                       || name.Contains(target, StringComparison.OrdinalIgnoreCase)
                       || target.Contains(name, StringComparison.OrdinalIgnoreCase);
            })
            // Same day can have both an AM and a PM shift (split shift) — keep both, drop exact duplicates only.
            .GroupBy(s => (s.Date, s.DayOfWeek, s.StartTime))
            .Select(g => g.First())
            .OrderBy(e => e.Date ?? DateTime.MaxValue)
            .ThenBy(e => ((int)e.DayOfWeek + 6) % 7)
            .ThenBy(e => e.StartTime)
            .ToList();
    }

    private static GeminiRosterResult ParseRosterJson(string rawModelText)
    {
        var json = UnwrapJson(rawModelText);
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;

        // Only people with at least one parsed shift count (skips e.g. the manager row of dots).
        var employees = new List<string>();

        var shifts = new List<ParsedRosterEntry>();
        if (root.TryGetProperty("shifts", out var shiftsEl) && shiftsEl.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in shiftsEl.EnumerateArray())
            {
                var name = GetString(item, "employeeName", "employee", "name");
                var location = GetString(item, "location", "store", "site");
                var dayRaw = GetString(item, "weekday", "dayOfWeek", "day");
                var dateRaw = GetString(item, "date");
                var section = (GetString(item, "section") ?? string.Empty).Trim().ToUpperInvariant();
                var startRaw = GetString(item, "start", "startTime");
                var endRaw = GetString(item, "end", "endTime");

                if (string.IsNullOrWhiteSpace(name))
                    continue;

                // The printed date is the source of truth; weekday is only a fallback.
                DateTime? date = TryParseDate(dateRaw, out var d) ? d : null;
                DayOfWeek day;
                if (date.HasValue)
                    day = date.Value.DayOfWeek;
                else if (string.IsNullOrWhiteSpace(dayRaw) || !TryParseDay(dayRaw, out day))
                    continue;

                var startHasMarker = HasAmPmMarker(startRaw);
                var start = ParseTime(startRaw);
                if (start is null)
                    continue;

                // Roster prints 12-hour times without am/pm; the PM block means afternoon/evening.
                if (section == "PM" && !startHasMarker && start.Value.Hours < 12)
                    start = start.Value.Add(TimeSpan.FromHours(12));

                var end = ParseTime(endRaw);
                var estimated = false;
                if (end is not null && !HasAmPmMarker(endRaw) && end.Value.Hours < 12 && end <= start)
                    end = end.Value.Add(TimeSpan.FromHours(12)); // e.g. start 17:00, end "9:30" -> 21:30
                if (end is null)
                {
                    end = start.Value.Hours >= 15 || section == "PM" ? DefaultPmEnd : DefaultAmEnd;
                    if (end <= start)
                        end = start.Value.Add(TimeSpan.FromHours(4));
                    estimated = true;
                }

                shifts.Add(new ParsedRosterEntry
                {
                    EmployeeName = name.Trim(),
                    Location = location?.Trim() ?? string.Empty,
                    DayOfWeek = day,
                    Date = date,
                    Section = section is "AM" or "PM" ? section : string.Empty,
                    StartTime = start,
                    EndTime = end,
                    EndTimeEstimated = estimated
                });

                if (!employees.Any(e => e.Equals(name.Trim(), StringComparison.OrdinalIgnoreCase)))
                    employees.Add(name.Trim());
            }
        }

        return new GeminiRosterResult
        {
            EmployeeNames = employees
                .GroupBy(n => NormalizeName(n))
                .Select(g => g.OrderByDescending(n => n.Length).First())
                .OrderBy(n => n, StringComparer.OrdinalIgnoreCase)
                .ToList(),
            Shifts = shifts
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

    private static readonly string[] DateFormats =
    [
        "yyyy-MM-dd", "yyyy-M-d", "dd-MMM-yy", "d-MMM-yy", "dd-MMM-yyyy", "d-MMM-yyyy", "dd/MM/yyyy", "d/M/yyyy"
    ];

    private static bool TryParseDate(string? raw, out DateTime date)
    {
        date = default;
        if (string.IsNullOrWhiteSpace(raw))
            return false;

        if (!DateTime.TryParseExact(raw.Trim(), DateFormats, CultureInfo.InvariantCulture,
                DateTimeStyles.None, out var parsed))
            return false;

        // Sanity check: a roster date should be near today; reject hallucinated years.
        if (Math.Abs((parsed - DateTime.Today).TotalDays) > 400)
            return false;

        date = parsed.Date;
        return true;
    }

    private static bool HasAmPmMarker(string? raw) =>
        !string.IsNullOrWhiteSpace(raw) && Regex.IsMatch(raw, @"\d\s*[AaPp]\.?\s*[Mm]?\.?\s*$");

    private static TimeSpan? ParseTime(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return null;

        // "6.30pm" -> "6:30pm", "7pm" -> "7:00pm"
        var text = raw.Trim().Replace('：', ':');
        text = Regex.Replace(text, @"^(\d{1,2})\.(\d{2})", "$1:$2");
        text = Regex.Replace(text, @"^(\d{1,2})\s*([AaPp]\.?\s*[Mm]?\.?)$", "$1:00$2");

        var amPm = Regex.Match(text, @"^(\d{1,2}):(\d{2})(?::\d{2})?\s*([AaPp])\.?\s*[Mm]?\.?$");
        if (amPm.Success)
        {
            var hour = int.Parse(amPm.Groups[1].Value, CultureInfo.InvariantCulture);
            var minute = int.Parse(amPm.Groups[2].Value, CultureInfo.InvariantCulture);
            var isPm = amPm.Groups[3].Value.StartsWith("P", StringComparison.OrdinalIgnoreCase);
            if (isPm && hour < 12) hour += 12;
            if (!isPm && hour == 12) hour = 0;
            return new TimeSpan(hour, minute, 0);
        }

        if (TimeSpan.TryParse(text, CultureInfo.InvariantCulture, out var ts))
            return new TimeSpan(ts.Hours, ts.Minutes, 0);

        var parts = text.Split(':');
        if (parts.Length >= 2 &&
            int.TryParse(parts[0], out var h) &&
            int.TryParse(parts[1], out var m))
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
}
