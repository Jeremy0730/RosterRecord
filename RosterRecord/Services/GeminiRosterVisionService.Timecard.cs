using System.Globalization;
using System.Text.Json;
using RosterRecord.Models;

namespace RosterRecord.Services;

/// <summary>Punch-card (time card) recognition. Shares the HTTP / parsing helpers of the roster reader.</summary>
public partial class GeminiRosterVisionService
{
    private const string TimecardPrompt = """
        You are transcribing a PHOTO of a paper punch card (time card) from a time clock.

        The card has a handwritten header (Name, Pay Period like "20 Nov - 26 Nov 26", Dept) and a table
        whose rows are printed by the time clock in dot-matrix font:
        - IN / START column, OUT / STOP column, then a daily/worked total and a running/accumulated total.
        - Each punch is a weekday abbreviation + time + A/P, e.g. "Fr 5:46P", "Th10:45A", "Sa10:21P".
          Weekday codes: Mo Tu We Th Fr Sa Su. A = am, P = pm.
          Look closely at the weekday letters: "Tu" and "Th", "Sa" and "Su" look alike in dot-matrix.
        - Sometimes a number is printed in front of the weekday (e.g. "11 Fr10:44A", "12 Th10:46A").
          That number is the MONTH (11 = November, 12 = December), printed when the month changes.
          It is NOT the day of the month.
        - Totals are hours:minutes, e.g. "3:50".
        Copy every non-empty row top to bottom exactly as printed. Read digits carefully (dot-matrix
        3/8, 1/7, 5/6 look similar); the daily total must equal OUT - IN, use it to double-check.

        Output:
        - name: handwritten name. payPeriodStart / payPeriodEnd: ISO yyyy-MM-dd from the handwritten
          pay period (a 2-digit year like "26" means 2026).
        - rows: for each printed row: month ("" if none printed), inDay, inTime ("10:44A" style),
          outDay, outTime, dailyTotal, runningTotal.
        """;

    private static readonly Dictionary<string, DayOfWeek> PunchDayCodes = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Mo"] = DayOfWeek.Monday,
        ["Tu"] = DayOfWeek.Tuesday,
        ["We"] = DayOfWeek.Wednesday,
        ["Th"] = DayOfWeek.Thursday,
        ["Fr"] = DayOfWeek.Friday,
        ["Sa"] = DayOfWeek.Saturday,
        ["Su"] = DayOfWeek.Sunday,
    };

    /// <summary>
    /// Reads a punch card. The card is read <see cref="VoteCount"/> times in parallel and only rows
    /// most reads agree on are kept (same idea as the roster vote).
    /// </summary>
    public async Task<TimecardResult> RecognizeTimecardAsync(
        byte[] imageBytes,
        string apiKey,
        string? modelId = null,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(apiKey))
            throw new InvalidOperationException("请先在设置中填写 Gemini API Key。");

        if (imageBytes.Length == 0)
            throw new InvalidOperationException("图片为空，请重新选择照片。");

        var model = string.IsNullOrWhiteSpace(modelId) ? DefaultModelId : modelId.Trim();
        var url = $"https://generativelanguage.googleapis.com/v1beta/models/{Uri.EscapeDataString(model)}:generateContent?key={Uri.EscapeDataString(apiKey.Trim())}";

        var payload = RosterImageProcessor.TryMakeUpright(imageBytes, MaxImageDimension) ?? imageBytes;
        var mimeType = DetectMimeType(payload);
        var base64 = Convert.ToBase64String(payload);

        var reads = await Task.WhenAll(Enumerable.Range(0, VoteCount)
            .Select(_ => TryReadTimecardAsync(url, mimeType, base64, ct)));
        var ok = reads.Where(r => r.Result is not null).Select(r => r.Result!).ToList();
        if (ok.Count == 0)
            throw new InvalidOperationException(reads.First(r => r.Error is not null).Error!);

        // Vote on whole rows (day + in + out).
        var punches = ok
            .SelectMany((r, i) => r.Punches.Select(p => (Read: i, Punch: p)))
            .GroupBy(x => (x.Punch.Day, x.Punch.In, x.Punch.Out))
            .Where(g => g.Select(x => x.Read).Distinct().Count() * 2 > ok.Count)
            .Select(g => new PunchRecord
            {
                Day = g.Key.Day,
                In = g.Key.In,
                Out = g.Key.Out,
                TotalMismatch = g.All(x => x.Punch.TotalMismatch)
            })
            .OrderBy(p => p.Day == DayOfWeek.Sunday ? 7 : (int)p.Day)
            .ThenBy(p => p.In)
            .ToList();

        return new TimecardResult
        {
            CardName = ok.Select(r => r.CardName).Where(n => !string.IsNullOrWhiteSpace(n))
                .GroupBy(n => n.Trim(), StringComparer.OrdinalIgnoreCase)
                .OrderByDescending(g => g.Count()).Select(g => g.Key).FirstOrDefault() ?? string.Empty,
            PeriodStart = ok.Select(r => r.PeriodStart).Where(d => d.HasValue)
                .GroupBy(d => d!.Value).OrderByDescending(g => g.Count()).Select(g => (DateTime?)g.Key).FirstOrDefault(),
            Punches = punches,
            RawText = $"// {ok.Count}/{VoteCount} 次识别投票\n" + ok[0].RawText
        };
    }

    private async Task<(TimecardResult? Result, string? Error)> TryReadTimecardAsync(
        string url, string mimeType, string base64, CancellationToken ct)
    {
        try
        {
            var (okResp, status, responseText) = await PostAsync(url, BuildTimecardRequest(mimeType, base64, enhanced: true), ct);
            if (!okResp && status == 400 && !IsApiKeyError(responseText))
                (okResp, status, responseText) = await PostAsync(url, BuildTimecardRequest(mimeType, base64, enhanced: false), ct);

            if (!okResp)
                return (null, TryExtractGeminiError(responseText)
                              ?? $"Gemini 请求失败（{status}）。请检查 API Key 与网络。");

            var raw = ExtractModelText(responseText);
            var parsed = ParseTimecardJson(raw);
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

    private static object BuildTimecardRequest(string mimeType, string base64, bool enhanced)
    {
        static object Obj(params string[] props) => new
        {
            type = "OBJECT",
            properties = props.ToDictionary(p => p, _ => (object)new { type = "STRING" }),
            required = props,
            propertyOrdering = props
        };

        var rowProps = new[] { "month", "inDay", "inTime", "outDay", "outTime", "dailyTotal", "runningTotal" };
        var schema = new
        {
            type = "OBJECT",
            properties = new Dictionary<string, object>
            {
                ["name"] = new { type = "STRING" },
                ["payPeriodStart"] = new { type = "STRING" },
                ["payPeriodEnd"] = new { type = "STRING" },
                ["rows"] = new { type = "ARRAY", items = Obj(rowProps) }
            },
            required = new[] { "name", "payPeriodStart", "payPeriodEnd", "rows" },
            propertyOrdering = new[] { "name", "payPeriodStart", "payPeriodEnd", "rows" }
        };

        var generationConfig = new Dictionary<string, object>
        {
            ["responseMimeType"] = "application/json",
            ["responseSchema"] = schema
        };
        if (enhanced)
        {
            generationConfig["mediaResolution"] = "MEDIA_RESOLUTION_HIGH";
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
                        new { inline_data = new { mime_type = mimeType, data = base64 } },
                        new { text = TimecardPrompt }
                    }
                }
            },
            generationConfig
        };
    }

    private static TimecardResult ParseTimecardJson(string rawModelText)
    {
        using var doc = JsonDocument.Parse(UnwrapJson(rawModelText));
        var root = doc.RootElement;
        var result = new TimecardResult
        {
            CardName = GetString(root, "name")?.Trim() ?? string.Empty,
            PeriodStart = ParsePeriodDate(GetString(root, "payPeriodStart"))
        };

        if (!root.TryGetProperty("rows", out var rows) || rows.ValueKind != JsonValueKind.Array)
            return result;

        foreach (var row in rows.EnumerateArray())
        {
            var dayRaw = (GetString(row, "inDay") ?? string.Empty).Trim();
            if (dayRaw.Length < 2 || !PunchDayCodes.TryGetValue(dayRaw[..2], out var day))
                continue;

            var inTime = ParseTime(GetString(row, "inTime"));
            var outTime = ParseTime(GetString(row, "outTime"));
            if (inTime is null || outTime is null)
                continue; // unfinished row (no clock-out yet)

            var worked = outTime.Value - inTime.Value;
            if (worked <= TimeSpan.Zero)
                worked += TimeSpan.FromDays(1);
            var total = ParseDuration(GetString(row, "dailyTotal"));

            result.Punches.Add(new PunchRecord
            {
                Day = day,
                In = inTime.Value,
                Out = outTime.Value,
                TotalMismatch = total is null || Math.Abs((total.Value - worked).TotalMinutes) > 1
            });
        }

        return result;
    }

    /// <summary>"3:50" → 3h50m.</summary>
    private static TimeSpan? ParseDuration(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return null;
        var parts = raw.Trim().Split(':', '.');
        return parts.Length == 2 &&
               int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var h) &&
               int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var m)
            ? new TimeSpan(h, m, 0)
            : null;
    }

    /// <summary>
    /// The year on a handwritten card is easy to misread (e.g. 2006), so keep day and month and pick
    /// the year that puts the date closest to today.
    /// </summary>
    private static DateTime? ParsePeriodDate(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw) ||
            !DateTime.TryParseExact(raw.Trim(), DateFormats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed))
            return null;

        var today = DateTime.Today;
        DateTime? best = null;
        foreach (var year in new[] { today.Year - 1, today.Year, today.Year + 1 })
        {
            if (parsed.Month == 2 && parsed.Day == 29 && !DateTime.IsLeapYear(year))
                continue;
            var candidate = new DateTime(year, parsed.Month, parsed.Day);
            if (best is null || Math.Abs((candidate - today).TotalDays) < Math.Abs((best.Value - today).TotalDays))
                best = candidate;
        }

        return best;
    }
}
