using System.Globalization;
using System.Text.RegularExpressions;
using Plugin.Maui.OCR;
using RosterRecord.Models;

namespace RosterRecord.Services;

public class RosterParserService
{
    private static readonly Regex TimeRangeRegex = new(
        @"(\d{1,2}[:：\.]\d{2}(?:[:：\.]\d{2})?)\s*[-~–—至到]\s*(\d{1,2}[:：\.]\d{2}(?:[:：\.]\d{2})?)",
        RegexOptions.Compiled);

    private static readonly Regex AmPmTimeRegex = new(
        @"\b(\d{1,2})[:：\.](\d{2})(?:[:：\.](\d{2}))?\s*([AaPp])\.?\s*[Mm]\.?\b",
        RegexOptions.Compiled);

    private static readonly Regex LooseTimeRegex = new(
        @"\b(\d{1,2})[:：\.](\d{2})(?:[:：\.](\d{2}))?\b",
        RegexOptions.Compiled);

    private static readonly HashSet<string> StopWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "Start", "End", "Name", "Location", "Store", "Shop",
        "Monday", "Tuesday", "Wednesday", "Thursday", "Friday", "Saturday", "Sunday",
        "Mon", "Tue", "Wed", "Thu", "Fri", "Sat", "Sun",
        "周一", "周二", "周三", "周四", "周五", "周六", "周日",
        "星期一", "星期二", "星期三", "星期四", "星期五", "星期六", "星期日",
        "Casuarina", "Gateway", "Alice", "Springs"
    };

    private static readonly Dictionary<string, DayOfWeek> DayMap = new(StringComparer.OrdinalIgnoreCase)
    {
        ["周一"] = DayOfWeek.Monday,
        ["星期一"] = DayOfWeek.Monday,
        ["Monday"] = DayOfWeek.Monday,
        ["Mon"] = DayOfWeek.Monday,
        ["周二"] = DayOfWeek.Tuesday,
        ["星期二"] = DayOfWeek.Tuesday,
        ["Tuesday"] = DayOfWeek.Tuesday,
        ["Tue"] = DayOfWeek.Tuesday,
        ["周三"] = DayOfWeek.Wednesday,
        ["星期三"] = DayOfWeek.Wednesday,
        ["Wednesday"] = DayOfWeek.Wednesday,
        ["Wed"] = DayOfWeek.Wednesday,
        ["周四"] = DayOfWeek.Thursday,
        ["星期四"] = DayOfWeek.Thursday,
        ["Thursday"] = DayOfWeek.Thursday,
        ["Thu"] = DayOfWeek.Thursday,
        ["周五"] = DayOfWeek.Friday,
        ["星期五"] = DayOfWeek.Friday,
        ["Friday"] = DayOfWeek.Friday,
        ["Fri"] = DayOfWeek.Friday,
        ["周六"] = DayOfWeek.Saturday,
        ["星期六"] = DayOfWeek.Saturday,
        ["Saturday"] = DayOfWeek.Saturday,
        ["Sat"] = DayOfWeek.Saturday,
        ["周日"] = DayOfWeek.Sunday,
        ["星期日"] = DayOfWeek.Sunday,
        ["Sunday"] = DayOfWeek.Sunday,
        ["Sun"] = DayOfWeek.Sunday,
    };

    private static readonly DayOfWeek[] WeekDays =
    [
        DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday,
        DayOfWeek.Thursday, DayOfWeek.Friday, DayOfWeek.Saturday, DayOfWeek.Sunday
    ];

    public List<string> ExtractEmployeeNames(OcrResult ocrResult)
    {
        var fromElements = ExtractShiftsFromElements(ocrResult.Elements)
            .Select(s => s.EmployeeName)
            .Where(n => !string.IsNullOrWhiteSpace(n));

        var fromText = ExtractShiftsFromText(GetBestText(ocrResult))
            .Select(s => s.EmployeeName)
            .Where(n => !string.IsNullOrWhiteSpace(n));

        return fromElements
            .Concat(fromText)
            .GroupBy(n => EmployeeNameMatching.FirstNameKey(n))
            .Select(g => g.Aggregate(EmployeeNameMatching.PreferCanonical)!)
            .OrderBy(n => n, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public List<string> ExtractEmployeeNames(string ocrText) =>
        ExtractShiftsFromText(ocrText)
            .Select(s => s.EmployeeName)
            .Where(n => !string.IsNullOrWhiteSpace(n))
            .GroupBy(n => EmployeeNameMatching.FirstNameKey(n))
            .Select(g => g.Aggregate(EmployeeNameMatching.PreferCanonical)!)
            .OrderBy(n => n, StringComparer.OrdinalIgnoreCase)
            .ToList();

    public List<ParsedRosterEntry> ParseForEmployee(OcrResult ocrResult, string employeeName)
    {
        var fromElements = FilterForEmployee(ExtractShiftsFromElements(ocrResult.Elements), employeeName);
        if (fromElements.Count > 0)
            return OrderByWeek(fromElements);

        var fromText = FilterForEmployee(ExtractShiftsFromText(GetBestText(ocrResult)), employeeName);
        if (fromText.Count > 0)
            return OrderByWeek(fromText);

        return ParseLegacyRowFormats(GetBestText(ocrResult), employeeName);
    }

    public List<ParsedRosterEntry> ParseForEmployee(string ocrText, string employeeName)
    {
        var fromText = FilterForEmployee(ExtractShiftsFromText(ocrText), employeeName);
        if (fromText.Count > 0)
            return OrderByWeek(fromText);

        return ParseLegacyRowFormats(ocrText, employeeName);
    }

    private static List<ParsedRosterEntry> FilterForEmployee(IEnumerable<ParsedRosterEntry> shifts, string employeeName) =>
        shifts
            .Where(s => EmployeeNameMatching.Matches(s.EmployeeName, employeeName))
            .GroupBy(s => (s.WeekNumber, s.DayOfWeek, s.StartTime?.Hours, s.StartTime?.Minutes, s.ShiftType))
            .Select(g => g.First())
            .ToList();

    private static List<ParsedRosterEntry> OrderByWeek(IEnumerable<ParsedRosterEntry> entries, DayOfWeek weekStartDay = WeekConfig.StartDay) =>
        entries
            .OrderBy(e => e.WeekNumber)
            .ThenBy(e => ((int)e.DayOfWeek - (int)weekStartDay + 7) % 7)
            .ThenBy(e => e.StartTime ?? TimeSpan.Zero)
            .ToList();

    public List<Shift> ToShifts(
        IEnumerable<ParsedRosterEntry> entries,
        Employee employee,
        DateTime weekStart,
        DayOfWeek weekStartDay = WeekConfig.StartDay)
    {
        var shifts = new List<Shift>();

        foreach (var entry in entries.Where(e => !e.IsOff))
        {
            var targetWeekStart = entry.WeekNumber > 1 ? weekStart.AddDays((entry.WeekNumber - 1) * 7) : weekStart;
            var date = entry.SpecificDate ?? GetDateForDay(targetWeekStart, entry.DayOfWeek, weekStartDay);
            var endTime = entry.EndTime ?? entry.StartTime!.Value.Add(ShiftDefaults.Duration);
            var shiftWeekStart = entry.SpecificDate.HasValue
                ? GetWeekStart(date, false, weekStartDay)
                : targetWeekStart.Date;

            shifts.Add(new Shift
            {
                EmployeeId = employee.Id,
                EmployeeName = employee.Name,
                Location = entry.Location ?? string.Empty,
                Date = date.Date,
                StartTime = entry.StartTime!.Value,
                EndTime = endTime,
                WeekStart = shiftWeekStart,
                EndTimeSource = entry.IsClockAdjusted
                    ? ShiftEndTimeSource.Clock
                    : entry.IsEndEstimated || entry.EndTime is null
                        ? ShiftEndTimeSource.Estimated
                        : ShiftEndTimeSource.Rostered
            });
        }

        return shifts;
    }

    public static DateTime GetWeekStart(DateTime reference, bool nextWeek, DayOfWeek weekStartDay = WeekConfig.StartDay)
    {
        var date = reference.Date;
        if (nextWeek)
            date = date.AddDays(7);

        var diff = ((int)date.DayOfWeek - (int)weekStartDay + 7) % 7;
        return date.AddDays(-diff);
    }

    private static string GetBestText(OcrResult ocrResult)
    {
        if (ocrResult.Lines is { Count: > 0 })
            return string.Join('\n', ocrResult.Lines);

        return ocrResult.AllText ?? string.Empty;
    }

    private static List<ParsedRosterEntry> ExtractShiftsFromElements(IList<OcrResult.OcrElement>? elements)
    {
        var result = new List<ParsedRosterEntry>();
        if (elements is null || elements.Count == 0)
            return result;

        var tokens = elements
            .Where(e => !string.IsNullOrWhiteSpace(e.Text))
            .Select(e => new Token(
                CleanToken(e.Text),
                e.X + e.Width / 2,
                e.Y + e.Height / 2,
                e.X,
                e.Y,
                Math.Max(e.Width, 1),
                Math.Max(e.Height, 1)))
            .Where(t => t.Text.Length > 0)
            .OrderBy(t => t.CenterY)
            .ThenBy(t => t.CenterX)
            .ToList();

        if (tokens.Count == 0)
            return result;

        var dayColumns = BuildDayColumns(tokens);
        var rows = ClusterRows(tokens);

        foreach (var row in rows)
        {
            var ordered = row.OrderBy(t => t.CenterX).ToList();
            var rowShiftIndex = 0;
            for (var i = 0; i < ordered.Count;)
            {
                if (!TryReadName(ordered, i, out var name, out var nameEnd) ||
                    !TryReadTime(ordered, nameEnd, out var start, out var afterStart) ||
                    !TryReadTime(ordered, afterStart, out var end, out var afterEnd))
                {
                    i++;
                    continue;
                }

                var anchorX = ordered[i].CenterX;
                var day = ResolveDay(anchorX, dayColumns);
                if (!day.HasValue && dayColumns.Count == 0)
                    day = WeekDays[rowShiftIndex % 7];

                if (day.HasValue)
                {
                    var employeeName = EmployeeNameMatching.NormalizeRecognizedName(name);
                    if (string.IsNullOrWhiteSpace(employeeName))
                    {
                        i = afterEnd;
                        continue;
                    }

                    result.Add(new ParsedRosterEntry
                    {
                        EmployeeName = employeeName,
                        DayOfWeek = day.Value,
                        StartTime = start,
                        EndTime = end
                    });
                    rowShiftIndex++;
                }

                i = afterEnd;
            }
        }

        return DeduplicateShifts(result);
    }

    private static readonly Regex NameStartEndRegex = new(
        @"(?<name>\b[A-Za-z\u4e00-\u9fff][A-Za-z\u4e00-\u9fff'’\-]{1,20}(?:\s+[A-Za-z\u4e00-\u9fff][A-Za-z\u4e00-\u9fff'’\-]{1,20})?)\s+" +
        @"(?<start>\d{1,2}[:：\.]\d{2}(?:[:：\.]\d{2})?\s*(?:[AaPp]\.?\s*[Mm]\.?)?)\s+" +
        @"(?<end>\d{1,2}[:：\.]\d{2}(?:[:：\.]\d{2})?\s*(?:[AaPp]\.?\s*[Mm]\.?)?)",
        RegexOptions.Compiled);

    private static List<ParsedRosterEntry> ExtractShiftsFromText(string ocrText)
    {
        var result = new List<ParsedRosterEntry>();
        if (string.IsNullOrWhiteSpace(ocrText))
            return result;

        var normalized = ocrText
            .Replace('\r', '\n')
            .Replace('\t', ' ');

        var lines = normalized.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var headerDayOrder = DetectDayOrder(string.Join(' ', lines.Take(Math.Min(3, lines.Length))));

        // Split flattened OCR by weekday labels: "... Friday Rachel 9:00 AM 9:00 PM Saturday ..."
        result.AddRange(ParseByDaySections(Regex.Replace(normalized, @"\s+", " ")));

        foreach (var line in lines)
        {
            var daysOnLine = DetectDayOrder(line);
            if (daysOnLine.Count == 1)
            {
                foreach (var shift in ReadShiftMatches(line))
                {
                    shift.DayOfWeek = daysOnLine[0];
                    result.Add(shift);
                }
                continue;
            }

            var order = daysOnLine.Count > 0 ? daysOnLine : headerDayOrder;
            result.AddRange(AssignDaysByIndex(ReadShiftMatches(line), order));
        }

        if (result.Count == 0)
            result.AddRange(AssignDaysByIndex(ReadShiftMatches(Regex.Replace(normalized, @"\s+", " ")), headerDayOrder));

        return DeduplicateShifts(result);
    }

    private static List<ParsedRosterEntry> ParseByDaySections(string flatText)
    {
        var result = new List<ParsedRosterEntry>();
        var dayMatches = new List<(int Index, int Length, DayOfWeek Day)>();

        foreach (var pair in DayMap.OrderByDescending(p => p.Key.Length))
        {
            var start = 0;
            while (start < flatText.Length)
            {
                var idx = flatText.IndexOf(pair.Key, start, StringComparison.OrdinalIgnoreCase);
                if (idx < 0) break;

                // Skip if already covered by a longer day label
                if (!dayMatches.Any(d => idx >= d.Index && idx < d.Index + d.Length))
                    dayMatches.Add((idx, pair.Key.Length, pair.Value));

                start = idx + pair.Key.Length;
            }
        }

        dayMatches = dayMatches.OrderBy(d => d.Index).ToList();
        if (dayMatches.Count == 0)
            return result;

        for (var i = 0; i < dayMatches.Count; i++)
        {
            var sectionStart = dayMatches[i].Index + dayMatches[i].Length;
            var sectionEnd = i + 1 < dayMatches.Count ? dayMatches[i + 1].Index : flatText.Length;
            if (sectionEnd <= sectionStart)
                continue;

            var section = flatText[sectionStart..sectionEnd];
            foreach (var shift in ReadShiftMatches(section))
            {
                shift.DayOfWeek = dayMatches[i].Day;
                result.Add(shift);
            }
        }

        return result;
    }

    private static List<ParsedRosterEntry> AssignDaysByIndex(List<ParsedRosterEntry> shifts, List<DayOfWeek> dayOrder)
    {
        if (shifts.Count == 0)
            return shifts;

        if (dayOrder.Count == 0)
            dayOrder = WeekDays.ToList();

        for (var i = 0; i < shifts.Count; i++)
            shifts[i].DayOfWeek = dayOrder[i % dayOrder.Count];

        return shifts;
    }

    private static List<ParsedRosterEntry> ReadShiftMatches(string text)
    {
        var list = new List<ParsedRosterEntry>();
        foreach (Match match in NameStartEndRegex.Matches(text))
        {
            var rawName = match.Groups["name"].Value.Trim();
            if (!IsLikelyName(rawName))
                continue;

            var start = ParseFlexibleTime(match.Groups["start"].Value);
            var end = ParseFlexibleTime(match.Groups["end"].Value);
            if (start is null || end is null)
                continue;

            var employeeName = EmployeeNameMatching.NormalizeRecognizedName(CollapseSpaces(rawName));
            if (string.IsNullOrWhiteSpace(employeeName))
                continue;

            list.Add(new ParsedRosterEntry
            {
                EmployeeName = employeeName,
                StartTime = start,
                EndTime = end
            });
        }

        return list;
    }

    private static List<ParsedRosterEntry> DeduplicateShifts(List<ParsedRosterEntry> shifts) =>
        shifts
            .GroupBy(s => (NormalizeName(s.EmployeeName), s.DayOfWeek, s.StartTime, s.EndTime))
            .Select(g => g.First())
            .ToList();

    private static List<DayOfWeek> DetectDayOrder(string headerText)
    {
        var found = new List<(int Index, DayOfWeek Day)>();
        foreach (var pair in DayMap)
        {
            // Prefer longer keys (Monday over Mon)
            var idx = headerText.IndexOf(pair.Key, StringComparison.OrdinalIgnoreCase);
            if (idx >= 0)
                found.Add((idx, pair.Value));
        }

        return found
            .GroupBy(f => f.Day)
            .Select(g => g.OrderByDescending(x => DayMap.First(d => d.Value == g.Key).Key.Length).First())
            .OrderBy(f => f.Index)
            .Select(f => f.Day)
            .ToList();
    }

    private static List<ParsedRosterEntry> ParseLegacyRowFormats(string ocrText, string employeeName)
    {
        var entries = new List<ParsedRosterEntry>();
        var lines = ocrText.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        for (var i = 0; i < lines.Length; i++)
        {
            if (!IsEmployeeLine(lines[i], employeeName))
                continue;

            var rowText = lines[i];
            if (i + 1 < lines.Length && !IsLikelyName(lines[i + 1]) && !ContainsDayKeyword(lines[i + 1]))
                rowText += " " + lines[i + 1];

            entries.AddRange(ParseRow(rowText, employeeName));
            break;
        }

        if (entries.Count == 0)
            entries.AddRange(ParseByDayColumns(lines, employeeName));

        return entries
            .GroupBy(e => e.DayOfWeek)
            .Select(g => g.First())
            .OrderBy(e => ((int)e.DayOfWeek + 6) % 7)
            .ToList();
    }

    private static IEnumerable<ParsedRosterEntry> ParseRow(string rowText, string employeeName)
    {
        var afterName = rowText;
        var nameIndex = rowText.IndexOf(employeeName, StringComparison.OrdinalIgnoreCase);
        if (nameIndex >= 0)
            afterName = rowText[(nameIndex + employeeName.Length)..];

        var matches = TimeRangeRegex.Matches(afterName).Cast<Match>().ToList();
        if (matches.Count >= 7)
        {
            for (var i = 0; i < Math.Min(matches.Count, 7); i++)
                yield return CreateEntry(WeekDays[i], matches[i]);
        }
    }

    private static IEnumerable<ParsedRosterEntry> ParseByDayColumns(string[] lines, string employeeName)
    {
        var employeeLineIndex = Array.FindIndex(lines, l => IsEmployeeLine(l, employeeName));
        if (employeeLineIndex < 0)
            yield break;

        for (var dayIndex = 0; dayIndex < 7; dayIndex++)
        {
            var day = WeekDays[dayIndex];
            var searchLines = lines.Skip(employeeLineIndex).Take(3);
            foreach (var line in searchLines)
            {
                var matches = TimeRangeRegex.Matches(line).Cast<Match>().ToList();
                if (matches.Count > dayIndex)
                {
                    yield return CreateEntry(day, matches[dayIndex]);
                    break;
                }
            }
        }
    }

    private static ParsedRosterEntry CreateEntry(DayOfWeek day, Match match)
    {
        return new ParsedRosterEntry
        {
            DayOfWeek = day,
            StartTime = ParseFlexibleTime(match.Groups[1].Value),
            EndTime = ParseFlexibleTime(match.Groups[2].Value)
        };
    }

    private static Dictionary<DayOfWeek, (int MinX, int MaxX, int CenterX)> BuildDayColumns(List<Token> tokens)
    {
        var headers = new List<(DayOfWeek Day, Token Token)>();
        foreach (var token in tokens)
        {
            if (TryMapDay(token.Text, out var day))
                headers.Add((day, token));
        }

        var unique = headers
            .GroupBy(h => h.Day)
            .Select(g => g.OrderBy(h => h.Token.Y).First())
            .OrderBy(h => h.Token.CenterX)
            .ToList();

        var columns = new Dictionary<DayOfWeek, (int MinX, int MaxX, int CenterX)>();
        if (unique.Count == 0)
            return columns;

        for (var i = 0; i < unique.Count; i++)
        {
            var left = i == 0
                ? int.MinValue / 4
                : (unique[i - 1].Token.CenterX + unique[i].Token.CenterX) / 2;
            var right = i == unique.Count - 1
                ? int.MaxValue / 4
                : (unique[i].Token.CenterX + unique[i + 1].Token.CenterX) / 2;

            columns[unique[i].Day] = (left, right, unique[i].Token.CenterX);
        }

        return columns;
    }

    private static DayOfWeek? ResolveDay(int x, Dictionary<DayOfWeek, (int MinX, int MaxX, int CenterX)> columns)
    {
        if (columns.Count == 0)
            return null;

        foreach (var pair in columns)
        {
            if (x >= pair.Value.MinX && x < pair.Value.MaxX)
                return pair.Key;
        }

        return columns.OrderBy(c => Math.Abs(c.Value.CenterX - x)).First().Key;
    }

    private static List<List<Token>> ClusterRows(List<Token> tokens)
    {
        var rows = new List<List<Token>>();
        if (tokens.Count == 0)
            return rows;

        var avgHeight = tokens.Average(t => (double)t.Height);
        var threshold = Math.Max(12, avgHeight * 0.7);

        foreach (var token in tokens.OrderBy(t => t.CenterY).ThenBy(t => t.CenterX))
        {
            var row = rows.LastOrDefault();
            if (row is null || Math.Abs(row.Average(t => t.CenterY) - token.CenterY) > threshold)
                rows.Add([token]);
            else
                row.Add(token);
        }

        return rows;
    }

    private static bool TryReadName(List<Token> row, int index, out string name, out int nextIndex)
    {
        name = string.Empty;
        nextIndex = index;
        if (index >= row.Count)
            return false;

        if (IsTimeToken(row[index].Text) || IsStopWord(row[index].Text) || !LooksLikeNamePart(row[index].Text))
            return false;

        var parts = new List<string> { row[index].Text };
        nextIndex = index + 1;

        // Merge "Lily" + "Tao"
        if (nextIndex < row.Count &&
            LooksLikeNamePart(row[nextIndex].Text) &&
            !IsTimeToken(row[nextIndex].Text) &&
            !IsStopWord(row[nextIndex].Text) &&
            row[nextIndex].X - (row[index].X + row[index].Width) < row[index].Width * 2)
        {
            parts.Add(row[nextIndex].Text);
            nextIndex++;
        }

        name = string.Join(' ', parts);
        if (IsStopWord(name) || !IsLikelyName(name))
            return false;

        return true;
    }

    private static bool TryReadTime(List<Token> row, int index, out TimeSpan time, out int nextIndex)
    {
        time = default;
        nextIndex = index;
        if (index >= row.Count)
            return false;

        // Time may be split: "9:00:00" + "AM"
        var combined = row[index].Text;
        var consumed = 1;
        if (index + 1 < row.Count && IsAmPmOnly(row[index + 1].Text))
        {
            combined = combined + " " + row[index + 1].Text;
            consumed = 2;
        }
        else if (index + 1 < row.Count &&
                 LooseTimeRegex.IsMatch(row[index].Text) &&
                 IsAmPmOnly(row[index + 1].Text))
        {
            combined = row[index].Text + " " + row[index + 1].Text;
            consumed = 2;
        }

        var parsed = ParseFlexibleTime(combined);
        if (parsed is null && index + 1 < row.Count)
        {
            combined = row[index].Text + row[index + 1].Text;
            parsed = ParseFlexibleTime(combined);
            if (parsed is not null)
                consumed = 2;
        }

        if (parsed is null)
            return false;

        time = parsed.Value;
        nextIndex = index + consumed;
        return true;
    }

    private static bool TryMapDay(string text, out DayOfWeek day)
    {
        var cleaned = CleanToken(text);
        if (DayMap.TryGetValue(cleaned, out day))
            return true;

        foreach (var pair in DayMap.OrderByDescending(p => p.Key.Length))
        {
            if (cleaned.Contains(pair.Key, StringComparison.OrdinalIgnoreCase))
            {
                day = pair.Value;
                return true;
            }
        }

        day = default;
        return false;
    }

    private static bool IsEmployeeLine(string line, string employeeName)
    {
        if (EmployeeNameMatching.Matches(line, employeeName))
            return true;

        var first = EmployeeNameMatching.FirstName(employeeName);
        if (string.IsNullOrEmpty(first))
            return false;

        return NormalizeName(line).Contains(EmployeeNameMatching.Compact(first), StringComparison.OrdinalIgnoreCase);
    }

    private static bool ContainsDayKeyword(string line) =>
        DayMap.Keys.Any(k => line.Contains(k, StringComparison.OrdinalIgnoreCase));

    private static bool IsLikelyName(string line)
    {
        var value = CollapseSpaces(line);
        if (value.Length is < 2 or > 30) return false;
        if (IsStopWord(value)) return false;
        if (value.Split(' ', StringSplitOptions.RemoveEmptyEntries).Any(IsStopWord)) return false;
        if (IsTimeToken(value)) return false;
        if (value.All(char.IsDigit)) return false;
        if (AmPmTimeRegex.IsMatch(value) || TimeRangeRegex.IsMatch(value)) return false;
        if (TryMapDay(value, out _)) return false;

        var letters = value.Count(char.IsLetter);
        return letters >= 2 && letters >= value.Count(c => !char.IsWhiteSpace(c)) / 2;
    }

    private static bool LooksLikeNamePart(string text)
    {
        var value = CleanToken(text);
        if (value.Length is < 2 or > 20) return false;
        if (IsStopWord(value) || IsTimeToken(value) || IsAmPmOnly(value)) return false;
        return value.Any(char.IsLetter) && value.All(c => char.IsLetter(c) || c is '\'' or '’' or '-');
    }

    private static bool IsStopWord(string text)
    {
        var value = CollapseSpaces(text);
        if (StopWords.Contains(value))
            return true;

        return value.Contains(' ') &&
               value.Split(' ', StringSplitOptions.RemoveEmptyEntries).All(StopWords.Contains);
    }

    private static bool IsTimeToken(string text) =>
        ParseFlexibleTime(text) is not null || AmPmTimeRegex.IsMatch(text) ||
        (LooseTimeRegex.IsMatch(text) && text.Any(char.IsDigit));

    private static bool IsAmPmOnly(string text)
    {
        var value = CleanToken(text).Replace(".", string.Empty).Replace(" ", string.Empty);
        return value.Equals("AM", StringComparison.OrdinalIgnoreCase)
               || value.Equals("PM", StringComparison.OrdinalIgnoreCase)
               || value.Equals("A", StringComparison.OrdinalIgnoreCase)
               || value.Equals("P", StringComparison.OrdinalIgnoreCase);
    }

    private static string NormalizeName(string value) =>
        CollapseSpaces(value).Replace(" ", string.Empty);

    private static string CollapseSpaces(string value) =>
        Regex.Replace(value.Trim(), @"\s+", " ");

    private static string CleanToken(string value) =>
        CollapseSpaces(value.Replace('|', ' ').Replace('_', ' '));

    private static TimeSpan? ParseFlexibleTime(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return null;

        var text = CleanToken(raw)
            .Replace('：', ':')
            .Replace('.', ':');

        var amPmMatch = AmPmTimeRegex.Match(text);
        if (amPmMatch.Success)
        {
            var hour = int.Parse(amPmMatch.Groups[1].Value, CultureInfo.InvariantCulture);
            var minute = int.Parse(amPmMatch.Groups[2].Value, CultureInfo.InvariantCulture);
            var isPm = amPmMatch.Groups[4].Value.StartsWith("P", StringComparison.OrdinalIgnoreCase);

            if (isPm && hour < 12) hour += 12;
            if (!isPm && hour == 12) hour = 0;
            if (hour is >= 0 and < 24 && minute is >= 0 and < 60)
                return new TimeSpan(hour, minute, 0);
        }

        // Bare 24h time like 17:30 or 9:00:00
        var loose = LooseTimeRegex.Match(text);
        if (loose.Success && !text.Contains('A', StringComparison.OrdinalIgnoreCase) &&
            !text.Contains('P', StringComparison.OrdinalIgnoreCase))
        {
            var hour = int.Parse(loose.Groups[1].Value, CultureInfo.InvariantCulture);
            var minute = int.Parse(loose.Groups[2].Value, CultureInfo.InvariantCulture);
            if (hour is >= 0 and < 24 && minute is >= 0 and < 60)
                return new TimeSpan(hour, minute, 0);
        }

        var normalized = text;
        if (TimeSpan.TryParse(normalized, CultureInfo.InvariantCulture, out var time))
            return time;

        return null;
    }

    private static DateTime GetDateForDay(DateTime weekStart, DayOfWeek day, DayOfWeek weekStartDay = WeekConfig.StartDay)
    {
        var monday = weekStart.Date;
        var offset = ((int)day - (int)weekStartDay + 7) % 7;
        return monday.AddDays(offset);
    }

    private sealed record Token(string Text, int CenterX, int CenterY, int X, int Y, int Width, int Height);
}
