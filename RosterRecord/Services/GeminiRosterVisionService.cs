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

public partial class GeminiRosterVisionService
{
    /// <summary>Most accurate free model in tests (handwritten roster read perfectly).</summary>
    public const string DefaultModelId = "gemini-3.5-flash-lite";

    /// <summary>Used automatically when the chosen model is busy / rate limited (429/503).</summary>
    public const string FallbackModelId = "gemini-3.1-flash-lite";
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
        var url = $"https://generativelanguage.googleapis.com/v1beta/models/{Uri.EscapeDataString(model)}:generateContent?key={Uri.EscapeDataString(apiKey.Trim())}";

        // 1) Upright, downsized copy (EXIF applied) used to locate the table.
        var preview = RosterImageProcessor.TryMakeUpright(imageBytes, MaxImageDimension) ?? imageBytes;

        // 2) Locate the table and crop it from the full-resolution original.
        var payload = preview;
        var box = await TryDetectTableAsync(url, preview, ct);
        if (box is { } b)
        {
            var crop = RosterImageProcessor.TryCropUpright(
                imageBytes,
                Math.Max(0, b.X0 - CropMargin), Math.Max(0, b.Y0 - CropMargin),
                Math.Min(1, b.X1 + CropMargin), Math.Min(1, b.Y1 + CropMargin),
                MaxImageDimension);
            if (crop is not null)
                payload = crop;
        }

        // 3) Read the grid several times in parallel and keep cells most reads agree on.
        //    Errors left after cropping are random, so a majority vote removes most of them.
        var mimeType = DetectMimeType(payload);
        var base64 = Convert.ToBase64String(payload);
        var reads = await Task.WhenAll(Enumerable.Range(0, VoteCount)
            .Select(_ => TryTranscribeAsync(url, mimeType, base64, ct)));

        var ok = reads.Where(r => r.Result is not null).Select(r => r.Result!).ToList();
        if (ok.Count == 0)
            throw new InvalidOperationException(reads.First(r => r.Error is not null).Error!);

        var shifts = Vote(ok.Select(r => r.Shifts).ToList());
        return new GeminiRosterResult
        {
            EmployeeNames = shifts
                .Select(s => s.EmployeeName)
                .GroupBy(NormalizeName, StringComparer.OrdinalIgnoreCase)
                .Select(g => g.OrderByDescending(n => n.Length).First())
                .OrderBy(n => n, StringComparer.OrdinalIgnoreCase)
                .ToList(),
            Shifts = shifts,
            RawText = $"// {ok.Count}/{VoteCount} 次识别投票，{(ReferenceEquals(payload, preview) ? "整图" : "已自动裁剪表格")}\n" + ok[0].RawText
        };
    }

    /// <summary>Number of parallel reads used for the majority vote.</summary>
    private const int VoteCount = 3;

    private async Task<(GeminiRosterResult? Result, string? Error)> TryTranscribeAsync(
        string url, string mimeType, string base64, CancellationToken ct)
    {
        try
        {
            // High image resolution + thinking first; some models reject those fields → plain request.
            var (ok, status, responseText) = await PostAsync(url, BuildRequest(mimeType, base64, enhanced: true), ct);
            if (!ok && status == 400 && !IsApiKeyError(responseText))
                (ok, status, responseText) = await PostAsync(url, BuildRequest(mimeType, base64, enhanced: false), ct);

            if (!ok)
                return (null, TryExtractGeminiError(responseText)
                              ?? $"Gemini 请求失败（{status}）。请检查 API Key 与网络。");

            var raw = ExtractModelText(responseText);
            var parsed = ParseRosterJson(raw);
            parsed.RawText = raw;
            return (parsed, null);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            return (null, ex.Message);
        }
    }

    private async Task<(double X0, double Y0, double X1, double Y1)?> TryDetectTableAsync(
        string url, byte[] image, CancellationToken ct)
    {
        try
        {
            var body = new
            {
                contents = new[]
                {
                    new
                    {
                        parts = new object[]
                        {
                            new { inline_data = new { mime_type = DetectMimeType(image), data = Convert.ToBase64String(image) } },
                            new { text = BoxPrompt }
                        }
                    }
                },
                generationConfig = new Dictionary<string, object>
                {
                    ["responseMimeType"] = "application/json",
                    ["responseSchema"] = new
                    {
                        type = "OBJECT",
                        properties = new Dictionary<string, object>
                        {
                            ["found"] = new { type = "BOOLEAN" },
                            ["box_2d"] = new { type = "ARRAY", items = new { type = "INTEGER" } }
                        },
                        required = new[] { "found", "box_2d" },
                        propertyOrdering = new[] { "found", "box_2d" }
                    }
                }
            };

            var (ok, _, responseText) = await PostAsync(url, body, ct);
            if (!ok)
                return null;

            using var doc = JsonDocument.Parse(UnwrapJson(ExtractModelText(responseText)));
            var root = doc.RootElement;
            if (!root.TryGetProperty("found", out var found) || found.ValueKind != JsonValueKind.True)
                return null;
            if (!root.TryGetProperty("box_2d", out var arr) || arr.ValueKind != JsonValueKind.Array || arr.GetArrayLength() != 4)
                return null;

            var v = arr.EnumerateArray().Select(e => e.TryGetDouble(out var x) ? x / 1000.0 : -1).ToArray();
            double y0 = v[0], x0 = v[1], y1 = v[2], x1 = v[3];
            if (v.Any(x => x < 0 || x > 1) || x1 <= x0 || y1 <= y0)
                return null;

            // Too small = probably wrong; nearly the whole image = cropping gains nothing.
            var area = (x1 - x0) * (y1 - y0);
            if (area < 0.03 || area > 0.85)
                return null;

            return (x0, y0, x1, y1);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            return null; // locating is only an optimisation
        }
    }

    /// <summary>
    /// Per-cell majority vote: a shift is kept when more than half of the reads contain it
    /// (same employee, day, AM/PM block) and the most common start/end among them is used.
    /// </summary>
    private static List<ParsedRosterEntry> Vote(List<List<ParsedRosterEntry>> reads)
    {
        if (reads.Count == 1)
            return reads[0];

        static string Key(ParsedRosterEntry e) =>
            $"{NormalizeName(e.EmployeeName).ToUpperInvariant()}|{e.Date?.ToString("yyyy-MM-dd") ?? e.DayOfWeek.ToString()}|{e.Section}|{(e.Section.Length == 0 ? e.StartTime?.ToString() : string.Empty)}";

        var votes = new Dictionary<string, List<ParsedRosterEntry>>();
        foreach (var read in reads)
        {
            foreach (var group in read.GroupBy(Key))
            {
                if (!votes.TryGetValue(group.Key, out var list))
                    votes[group.Key] = list = [];
                list.Add(group.First()); // one vote per read
            }
        }

        return votes.Values
            .Where(list => list.Count * 2 > reads.Count)
            .Select(list => list
                .GroupBy(e => (e.StartTime, e.EndTime))
                .OrderByDescending(g => g.Count())
                .First()
                .First())
            .ToList();
    }

    /// <summary>Longest side of the image sent to Gemini (photos are ~4000-6000 px).</summary>
    public const int MaxImageDimension = 3072;

    /// <summary>Extra border around the detected table, as a fraction of the image size.</summary>
    public const double CropMargin = 0.04;

    // Step 1: find the table. A phone photo usually has lots of wall around the sheet; cropping to
    // the table makes the digits several times larger for the model (tested: ~72/74 -> 74/74).
    private const string BoxPrompt = """
        This photo shows a printed staff roster (a table with dates across the top and staff names
        down the left side), possibly with one or two weekly tables side by side.
        Return the bounding box that tightly contains ALL roster tables, including the weekday and
        date header rows and the staff name column. Exclude the wall, clips and notes below the table.
        box_2d is [ymin, xmin, ymax, xmax] normalized to 0-1000. Set found=false if there is no table.
        """;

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
        - Directly under the "AM" label there is a MANAGER row (e.g. "William") that only holds
          evening times like "7pm", "6.30pm" and dots (•); the same name appears again at the very
          bottom with a row of dots. It is NOT a staff row: never output it as a row, and never move
          a staff member's times (e.g. BEN's 10:00 just below it) into it.
        - The table is split into an "AM" block and a "PM" block. Each block lists staff names in the
          left column (e.g. BEN, ATI, Tresna, Alisa). The same names appear in both blocks.
        - A cell holds only a START time like "10:00", "10:30", "5:00", "5:45" (no am/pm, no end time).
        - Grey shaded cells = closed. Blank cells = not working. Both are output as "".

        How to read reliably:
        1. For each table, list its date columns left to right (usually 7).
        2. BEFORE reading rows, look at each column of each block on its own and note the columns
           that contain NO printed time at all in that block (grey/closed or simply blank).
           Restaurants often have days without a lunch shift, so whole AM columns can be empty even
           when the neighbouring days are full. Do not assume a day follows the pattern of other days.
        3. Then go block by block (AM, then PM) and name row by name row. Each name owns a band of
           roughly two thin printed lines; a time belongs to the name whose band it sits in, even if
           it is printed slightly lower than the name label.
        4. COLUMN ASSIGNMENT IS THE HARDEST PART. The photo is usually tilted, so columns lean and
           lower rows drift sideways. Decide the column of every time by following the vertical grid
           lines down from the date header, and by checking which time sits directly above/below it
           in neighbouring rows. NEVER assign columns by counting the times in a row from the left:
           a row with gaps (e.g. "5:45 5:45 _ 5:45") must keep its blank cells in place.
        5. Inside one column the names are always in the same top-to-bottom order as the left
           column, and some names can be skipped. Times inside a column normally do not decrease
           from top to bottom – use this to double-check which row a time is in.
        6. Read every digit carefully: 10:00 vs 10:30 vs 10:45, 5:00 vs 5:30 vs 5:45.

        Output format:
        - tables: one entry per weekly table, left to right.
          - dates: ISO yyyy-MM-dd for each date column, left to right (year "26" = 2026);
            use "" for a column without a printed date.
          - weekdays: English full weekday (Monday..Sunday) for each column, same order.
        - blankColumns: one entry per (table, block): table, section, and columns = the 0-based
          indexes of the columns with no printed time anywhere in that block (from step 2).
          Every row must leave these columns "".
        - rows: one entry per (table, block, staff name) – include every staff name of every block,
          even if the whole row is empty.
          - table: 0-based index into tables.
          - section: "AM" or "PM" (the block), or "" if the roster has no such blocks.
          - name: the name exactly as printed in the left column.
          - cells: EXACTLY one string per column of that table, left to right. The time exactly as
            printed (e.g. "5:30", keep am/pm only if printed), or "" for a blank / grey cell.
            If a cell shows a range like "9:00-17:30", copy it as is.
        """;

    private static object BuildRequest(string mimeType, string base64, bool enhanced)
    {
        // Grid output: one fixed-length cells array per name row, so the model must decide every
        // column explicitly (a sparse list let it shift times left when a row had gaps).
        var tableSchema = new
        {
            type = "OBJECT",
            properties = new Dictionary<string, object>
            {
                ["dates"] = new { type = "ARRAY", items = new { type = "STRING" } },
                ["weekdays"] = new { type = "ARRAY", items = new { type = "STRING" } },
            },
            required = new[] { "dates", "weekdays" },
            propertyOrdering = new[] { "dates", "weekdays" }
        };

        var rowSchema = new
        {
            type = "OBJECT",
            properties = new Dictionary<string, object>
            {
                ["table"] = new { type = "INTEGER" },
                ["section"] = new { type = "STRING" },
                ["name"] = new { type = "STRING" },
                ["cells"] = new { type = "ARRAY", items = new { type = "STRING" } },
            },
            required = new[] { "table", "section", "name", "cells" },
            propertyOrdering = new[] { "table", "section", "name", "cells" }
        };

        // Generated before rows as a reasoning step: the model first decides which columns are empty
        // in each block, which stops it "continuing the pattern" into a blank day (a Monday without
        // lunch). Not used to delete cells in code: tests showed it sometimes marks a full column
        // blank (Sunday PM under the grey AM block), and the vote handles the rest better.
        var blankSchema = new
        {
            type = "OBJECT",
            properties = new Dictionary<string, object>
            {
                ["table"] = new { type = "INTEGER" },
                ["section"] = new { type = "STRING" },
                ["columns"] = new { type = "ARRAY", items = new { type = "INTEGER" } },
            },
            required = new[] { "table", "section", "columns" },
            propertyOrdering = new[] { "table", "section", "columns" }
        };

        var schema = new
        {
            type = "OBJECT",
            properties = new Dictionary<string, object>
            {
                ["tables"] = new { type = "ARRAY", items = tableSchema },
                ["blankColumns"] = new { type = "ARRAY", items = blankSchema },
                ["rows"] = new { type = "ARRAY", items = rowSchema }
            },
            required = new[] { "tables", "blankColumns", "rows" },
            propertyOrdering = new[] { "tables", "blankColumns", "rows" }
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
        // Busy / out of free quota: retry briefly, then switch to the fallback model.
        var fallbackUrl = url.Replace($"/models/{DefaultModelId}:", $"/models/{FallbackModelId}:", StringComparison.Ordinal);
        if (fallbackUrl == url)
            return await PostWithRetryAsync(url, body, [2, 5, 10], ct);

        var first = await PostWithRetryAsync(url, body, [3], ct);
        if (first.Ok || first.Status is not (429 or 500 or 503))
            return first;

        return await PostWithRetryAsync(fallbackUrl, body, [2, 5, 10], ct);
    }

    private async Task<(bool Ok, int Status, string Body)> PostWithRetryAsync(
        string url, object body, int[] delaysSeconds, CancellationToken ct)
    {
        // Gemini often answers 503 (overloaded) / 429 (rate limit) for a few seconds; retry those.
        for (var attempt = 0; ; attempt++)
        {
            using var response = await _httpClient.PostAsJsonAsync(url, body, ct);
            var text = await response.Content.ReadAsStringAsync(ct);
            var status = (int)response.StatusCode;
            var retryable = status is 429 or 500 or 503;
            if (response.IsSuccessStatusCode || !retryable || attempt >= delaysSeconds.Length)
                return (response.IsSuccessStatusCode, status, text);

            await Task.Delay(TimeSpan.FromSeconds(delaysSeconds[attempt]), ct);
        }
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

        var shifts = new List<ParsedRosterEntry>();

        // Grid format: tables[] with column dates + rows[] with one cell per column.
        if (root.TryGetProperty("rows", out var rowsEl) && rowsEl.ValueKind == JsonValueKind.Array)
        {
            var tables = new List<(List<string> Dates, List<string> Weekdays)>();
            if (root.TryGetProperty("tables", out var tablesEl) && tablesEl.ValueKind == JsonValueKind.Array)
            {
                foreach (var t in tablesEl.EnumerateArray())
                    tables.Add((GetStringArray(t, "dates"), GetStringArray(t, "weekdays")));
            }

            // Staff names are printed in both the AM and the PM block; a name found in only one block
            // when both exist is the manager row (e.g. "William" under the AM label) – skip it.
            var namesBySection = rowsEl.EnumerateArray()
                .Select(r => (Section: (GetString(r, "section") ?? string.Empty).Trim().ToUpperInvariant(),
                              Name: NormalizeName(GetString(r, "name", "employeeName") ?? string.Empty).ToUpperInvariant()))
                .Where(x => x.Name.Length > 0)
                .GroupBy(x => x.Section)
                .ToDictionary(g => g.Key, g => g.Select(x => x.Name).ToHashSet());
            var bothBlocks = namesBySection.TryGetValue("AM", out var amNames) && namesBySection.TryGetValue("PM", out var pmNames)
                ? amNames.Intersect(pmNames).ToHashSet()
                : null;

            foreach (var row in rowsEl.EnumerateArray())
            {
                var rowName = NormalizeName(GetString(row, "name", "employeeName") ?? string.Empty).ToUpperInvariant();
                if (bothBlocks is { Count: > 0 } && !bothBlocks.Contains(rowName))
                    continue;

                var tableIndex = row.TryGetProperty("table", out var ti) && ti.ValueKind == JsonValueKind.Number
                    ? ti.GetInt32()
                    : 0;
                if (tableIndex < 0 || tableIndex >= tables.Count)
                    continue;

                var (dates, weekdays) = tables[tableIndex];
                var name = GetString(row, "name", "employeeName");
                var section = GetString(row, "section");
                var cells = GetStringArray(row, "cells");

                // Cells map to columns by position; extra cells beyond the header are dropped.
                for (var col = 0; col < cells.Count && col < Math.Max(dates.Count, weekdays.Count); col++)
                {
                    var cell = cells[col].Trim();
                    if (cell.Length == 0)
                        continue;

                    // "9:00-17:30" style cells carry their own end time.
                    var parts = Regex.Split(cell, @"\s*[-–~至]\s*");
                    var entry = BuildEntry(
                        name, section,
                        col < dates.Count ? dates[col] : null,
                        col < weekdays.Count ? weekdays[col] : null,
                        parts[0],
                        parts.Length > 1 ? parts[1] : null,
                        null);
                    if (entry is not null)
                        shifts.Add(entry);
                }
            }
        }

        // Legacy flat format: shifts[] with one item per shift.
        if (shifts.Count == 0 && root.TryGetProperty("shifts", out var shiftsEl) && shiftsEl.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in shiftsEl.EnumerateArray())
            {
                var entry = BuildEntry(
                    GetString(item, "employeeName", "employee", "name"),
                    GetString(item, "section"),
                    GetString(item, "date"),
                    GetString(item, "weekday", "dayOfWeek", "day"),
                    GetString(item, "start", "startTime"),
                    GetString(item, "end", "endTime"),
                    GetString(item, "location", "store", "site"));
                if (entry is not null)
                    shifts.Add(entry);
            }
        }

        // Only people with at least one parsed shift count (skips e.g. the manager row of dots).
        var employees = shifts.Select(s => s.EmployeeName).ToList();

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

    private static ParsedRosterEntry? BuildEntry(
        string? name, string? sectionRaw, string? dateRaw, string? dayRaw,
        string? startRaw, string? endRaw, string? location)
    {
        if (string.IsNullOrWhiteSpace(name))
            return null;

        var section = (sectionRaw ?? string.Empty).Trim().ToUpperInvariant();

        // The printed date is the source of truth; weekday is only a fallback.
        DateTime? date = TryParseDate(dateRaw, out var d) ? d : null;
        DayOfWeek day;
        if (date.HasValue)
            day = date.Value.DayOfWeek;
        else if (string.IsNullOrWhiteSpace(dayRaw) || !TryParseDay(dayRaw, out day))
            return null;

        var start = ParseTime(startRaw);
        if (start is null)
            return null;

        // Roster prints 12-hour times without am/pm; the PM block means afternoon/evening.
        if (section == "PM" && !HasAmPmMarker(startRaw) && start.Value.Hours < 12)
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

        return new ParsedRosterEntry
        {
            EmployeeName = name.Trim(),
            Location = location?.Trim() ?? string.Empty,
            DayOfWeek = day,
            Date = date,
            Section = section is "AM" or "PM" ? section : string.Empty,
            StartTime = start,
            EndTime = end,
            EndTimeEstimated = estimated
        };
    }

    private static List<string> GetStringArray(JsonElement element, string name)
    {
        var list = new List<string>();
        if (element.TryGetProperty(name, out var arr) && arr.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in arr.EnumerateArray())
                list.Add(item.ValueKind == JsonValueKind.String ? item.GetString() ?? string.Empty : string.Empty);
        }

        return list;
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
