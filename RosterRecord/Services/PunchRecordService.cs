using System.Text.RegularExpressions;
using RosterRecord.Data;
using RosterRecord.Models;

namespace RosterRecord.Services;

public sealed class PunchApplyResult
{
    public int Updated { get; set; }
    public int Created { get; set; }
    public int Removed { get; set; }
    public int Total => Updated + Created + Removed;
}

public class PunchRecordService
{
    private readonly EmployeeRepository _employeeRepository;
    private readonly ShiftRepository _shiftRepository;

    public PunchRecordService(EmployeeRepository employeeRepository, ShiftRepository shiftRepository)
    {
        _employeeRepository = employeeRepository;
        _shiftRepository = shiftRepository;
    }

    public static List<ParsedPunchRecord> Merge(
        IEnumerable<ParsedPunchRecord> existing,
        IEnumerable<ParsedPunchRecord> incoming)
    {
        return existing.Concat(incoming)
            .GroupBy(p => (
                NormalizeName(p.EmployeeName),
                p.HasDate ? p.Date.Date : DateTime.MinValue,
                p.Weekday,
                p.MonthNumber,
                p.ClockIn?.Hours,
                p.ClockIn?.Minutes,
                p.ClockOut?.Hours,
                p.ClockOut?.Minutes,
                p.ShiftType.ToUpperInvariant()))
            .Select(g => g.Last())
            .OrderBy(p => p.Date)
            .ThenBy(p => p.ClockIn ?? TimeSpan.Zero)
            .ToList();
    }

    public static PunchApplyResult ApplyToRosterEntries(
        IList<ParsedRosterEntry> shifts,
        IReadOnlyList<ParsedPunchRecord> punches,
        DateTime week1Start,
        DayOfWeek weekStartDay)
    {
        var result = new PunchApplyResult();
        foreach (var punch in punches)
            punch.IsMatched = false;

        foreach (var shift in shifts)
        {
            if (!shift.IsClockAdjusted || !shift.StartTime.HasValue)
                continue;
            if (shift.IsPunchCreated)
                continue;

            shift.EndTime = shift.StartTime.Value.Add(ShiftDefaults.Duration);
            shift.IsClockAdjusted = false;
            shift.IsEndEstimated = true;
        }

        for (var i = shifts.Count - 1; i >= 0; i--)
        {
            if (shifts[i].IsPunchCreated)
                shifts.RemoveAt(i);
        }

        var used = new HashSet<ParsedRosterEntry>();
        DateTime? lockedWeekStart = null;

        foreach (var punch in punches.Where(p => p.ClockOut.HasValue)
                     .OrderBy(p => p.HasDate ? 0 : 1)
                     .ThenBy(p => p.PeriodStart.HasValue ? 0 : 1)
                     .ThenBy(p => p.MonthNumber.HasValue ? 0 : 1)
                     .ThenBy(p => p.Date)
                     .ThenBy(p => p.ClockIn ?? TimeSpan.Zero))
        {
            var resolved = ResolvePunchDate(punch, week1Start, weekStartDay);
            var candidates = shifts
                .Where(s => !s.IsOff && !s.IsPunchCreated && !used.Contains(s) && NamesMatch(s.EmployeeName, punch.EmployeeName))
                .Where(s =>
                {
                    var shiftDate = ResolveEntryDate(s, week1Start, weekStartDay);
                    if (lockedWeekStart.HasValue)
                    {
                        var weekEnd = lockedWeekStart.Value.AddDays(6);
                        if (shiftDate < lockedWeekStart.Value || shiftDate > weekEnd)
                            return false;
                    }

                    return PunchAlignsWithDate(punch, shiftDate, resolved);
                })
                .ToList();

            var best = FindBestEntry(candidates, punch);
            if (best is not null)
            {
                ApplyPunchTimes(best, punch);
                punch.IsMatched = true;
                used.Add(best);
                result.Updated++;
                lockedWeekStart ??= RosterParserService.GetWeekStart(
                    ResolveEntryDate(best, week1Start, weekStartDay), false, weekStartDay);
                continue;
            }

            if (TryCreateRosterEntry(punch, resolved, week1Start, weekStartDay, out var extra))
            {
                shifts.Add(extra);
                used.Add(extra);
                punch.IsMatched = true;
                result.Created++;
                lockedWeekStart ??= RosterParserService.GetWeekStart(extra.SpecificDate!.Value, false, weekStartDay);
            }
        }

        result.Removed = RemoveUnmatchedRosterEntries(shifts, punches, used, week1Start, weekStartDay);
        return result;
    }

    public async Task<PunchApplyResult> ApplyToSavedShiftsAsync(
        IReadOnlyList<ParsedPunchRecord> punches,
        string? fallbackEmployeeName = null,
        DayOfWeek weekStartDay = WeekConfig.StartDay,
        decimal defaultHourlyWage = 0)
    {
        var employees = await _employeeRepository.ListAsync();
        var usedShiftIds = new HashSet<int>();
        var result = new PunchApplyResult();

        // Lock the punch-card week up front so weekday-only rows resolve to that week,
        // not to "today" (which previously left last week's estimated roster untouched).
        DateTime? lockedWeekStart = null;
        var cardPeriod = punches.Select(p => p.PeriodStart).FirstOrDefault(d => d.HasValue);
        if (cardPeriod.HasValue)
        {
            lockedWeekStart = RosterParserService.GetWeekStart(cardPeriod.Value, false, weekStartDay);
        }
        else
        {
            var dated = punches.Where(p => p.HasDate).Select(p => p.Date.Date).ToList();
            if (dated.Count > 0)
                lockedWeekStart = RosterParserService.GetWeekStart(dated.Min(), false, weekStartDay);
        }

        foreach (var punch in punches)
            punch.IsMatched = false;

        foreach (var punch in punches.Where(p => p.ClockOut.HasValue)
                     .OrderBy(p => p.HasDate ? 0 : 1)
                     .ThenBy(p => p.PeriodStart.HasValue ? 0 : 1)
                     .ThenBy(p => p.MonthNumber.HasValue ? 0 : 1)
                     .ThenBy(p => p.Date)
                     .ThenBy(p => p.ClockIn ?? TimeSpan.Zero))
        {
            var name = string.IsNullOrWhiteSpace(punch.EmployeeName)
                ? fallbackEmployeeName
                : punch.EmployeeName;
            if (string.IsNullOrWhiteSpace(name))
                continue;

            var employee = FindEmployee(employees, name);
            if (employee is null)
            {
                await _employeeRepository.EnsureExistsAsync(name.Trim(), defaultHourlyWage);
                employees = await _employeeRepository.ListAsync();
                employee = FindEmployee(employees, name);
            }

            if (employee is null)
                continue;

            // Weekday-only punches without a card period must not resolve against "today"
            // (that rewrites the current kitchen week when importing last week's card).
            DateTime? resolved = null;
            if (punch.PeriodStart.HasValue || punch.HasDate || punch.MonthNumber.HasValue || lockedWeekStart.HasValue)
            {
                var hint = punch.HasDate
                    ? punch.Date
                    : punch.PeriodStart
                      ?? lockedWeekStart
                      ?? DateTime.Today;
                resolved = ResolvePunchDate(punch, hint, weekStartDay);
            }

            // Never scan a wide date range — that can latch onto another week's similar clock-in.
            if (!TryGetSearchWindow(punch, resolved, lockedWeekStart, weekStartDay, out var from, out var to))
                continue;

            var dayShifts = await _shiftRepository.GetByEmployeeRangeAsync(employee.Id, from, to);
            var candidates = dayShifts
                .Where(s => !usedShiftIds.Contains(s.Id) && PunchAlignsWithDate(punch, s.Date, resolved))
                .ToList();
            var best = FindBestShift(candidates, punch);
            if (best is not null)
            {
                ApplyPunchTimes(best, punch);
                await _shiftRepository.UpsertAsync(best);
                punch.IsMatched = true;
                usedShiftIds.Add(best.Id);
                result.Updated++;
                lockedWeekStart ??= best.WeekStart != default
                    ? best.WeekStart.Date
                    : RosterParserService.GetWeekStart(best.Date, false, weekStartDay);
                continue;
            }

            if (resolved is null)
                continue;

            // Only create when the punch date is inside the known card period / locked week.
            if (lockedWeekStart.HasValue)
            {
                var weekEnd = lockedWeekStart.Value.AddDays(6);
                if (resolved.Value.Date < lockedWeekStart.Value || resolved.Value.Date > weekEnd)
                    continue;
            }

            var created = CreateShiftFromPunch(employee, punch, resolved.Value, weekStartDay);
            await _shiftRepository.UpsertAsync(created);
            punch.IsMatched = true;
            usedShiftIds.Add(created.Id);
            result.Created++;
            lockedWeekStart ??= created.WeekStart.Date;
        }

        result.Removed = await RemoveUnmatchedSavedShiftsAsync(
            punches, fallbackEmployeeName, employees, usedShiftIds, weekStartDay, lockedWeekStart);
        return result;
    }

    public static ParsedRosterEntry? FindBestEntry(IReadOnlyList<ParsedRosterEntry> candidates, ParsedPunchRecord punch)
    {
        var ranked = candidates
            .Select(s => (Shift: s, Delta: MinutesFromPunchStart(s.StartTime, punch), SamePeriod: SameShiftPeriod(s.StartTime, punch)))
            .OrderBy(x => x.Delta)
            .ThenByDescending(x => x.SamePeriod)
            .ToList();

        var withinWindow = ranked.FirstOrDefault(x => x.Delta <= ShiftDefaults.ClockInMatchMinutes);
        if (withinWindow.Shift is not null)
            return withinWindow.Shift;

        // Roster start can drift more than 30 minutes from the punch stamp — still prefer
        // same AM/PM on that day, then the only remaining candidate.
        var samePeriod = ranked.FirstOrDefault(x => x.SamePeriod);
        if (samePeriod.Shift is not null)
            return samePeriod.Shift;

        return ranked.Count == 1 ? ranked[0].Shift : null;
    }

    public static Shift? FindBestShift(IReadOnlyList<Shift> candidates, ParsedPunchRecord punch)
    {
        var ranked = candidates
            .Select(s => (Shift: s, Delta: MinutesFromPunchStart(s.StartTime, punch), SamePeriod: SameShiftPeriod(s.StartTime, punch)))
            .OrderBy(x => x.Delta)
            .ThenByDescending(x => x.SamePeriod)
            .ToList();

        var withinWindow = ranked.FirstOrDefault(x => x.Delta <= ShiftDefaults.ClockInMatchMinutes);
        if (withinWindow.Shift is not null)
            return withinWindow.Shift;

        var samePeriod = ranked.FirstOrDefault(x => x.SamePeriod);
        if (samePeriod.Shift is not null)
            return samePeriod.Shift;

        return ranked.Count == 1 ? ranked[0].Shift : null;
    }

    private static bool SameShiftPeriod(TimeSpan? rosterStart, ParsedPunchRecord punch)
    {
        var punchStart = PunchStart(punch);
        if (!rosterStart.HasValue || punchStart is null)
            return false;

        var rosterPm = rosterStart.Value.Hours >= 15;
        var punchPm = punchStart.Value.Hours >= 15
                      || punch.ShiftType.Equals("PM", StringComparison.OrdinalIgnoreCase);
        return rosterPm == punchPm;
    }

    private static void ApplyPunchTimes(ParsedRosterEntry entry, ParsedPunchRecord punch)
    {
        if (punch.ClockIn.HasValue)
            entry.StartTime = punch.ClockIn;
        entry.EndTime = punch.ClockOut;
        entry.IsClockAdjusted = true;
        entry.IsEndEstimated = false;
        if (!string.IsNullOrWhiteSpace(punch.ShiftType))
            entry.ShiftType = punch.ShiftType;
    }

    private static void ApplyPunchTimes(Shift shift, ParsedPunchRecord punch)
    {
        if (punch.ClockIn.HasValue)
            shift.StartTime = punch.ClockIn.Value;
        shift.EndTime = punch.ClockOut;
        shift.EndTimeSource = ShiftEndTimeSource.Clock;
    }

    private static bool TryCreateRosterEntry(
        ParsedPunchRecord punch,
        DateTime? resolved,
        DateTime week1Start,
        DayOfWeek weekStartDay,
        out ParsedRosterEntry extra)
    {
        extra = null!;
        if (resolved is null || string.IsNullOrWhiteSpace(punch.EmployeeName) || !punch.ClockOut.HasValue)
            return false;

        var date = resolved.Value.Date;
        var start = punch.ClockIn ?? InferStartFromOut(punch.ClockOut.Value);
        var weekStart = RosterParserService.GetWeekStart(date, false, weekStartDay);
        var weekNumber = 1 + Math.Max(0, (int)Math.Floor((weekStart - week1Start.Date).TotalDays / 7.0));

        extra = new ParsedRosterEntry
        {
            EmployeeName = punch.EmployeeName.Trim(),
            DayOfWeek = date.DayOfWeek,
            StartTime = start,
            EndTime = punch.ClockOut,
            WeekNumber = Math.Max(1, weekNumber),
            ShiftType = string.IsNullOrWhiteSpace(punch.ShiftType)
                ? InferShiftType(start)
                : punch.ShiftType,
            SpecificDate = date,
            IsEndEstimated = false,
            IsClockAdjusted = true,
            IsPunchCreated = true
        };
        return true;
    }

    private static Shift CreateShiftFromPunch(
        Employee employee,
        ParsedPunchRecord punch,
        DateTime date,
        DayOfWeek weekStartDay)
    {
        var start = punch.ClockIn ?? InferStartFromOut(punch.ClockOut!.Value);
        return new Shift
        {
            EmployeeId = employee.Id,
            EmployeeName = employee.Name,
            Date = date.Date,
            StartTime = start,
            EndTime = punch.ClockOut,
            WeekStart = RosterParserService.GetWeekStart(date, false, weekStartDay),
            EndTimeSource = ShiftEndTimeSource.Clock
        };
    }

    private static int RemoveUnmatchedRosterEntries(
        IList<ParsedRosterEntry> shifts,
        IReadOnlyList<ParsedPunchRecord> punches,
        HashSet<ParsedRosterEntry> used,
        DateTime week1Start,
        DayOfWeek weekStartDay)
    {
        if (!TryGetPunchCoverage(punches, week1Start, weekStartDay, out var from, out var to))
            return 0;

        var names = punches
            .Select(p => p.EmployeeName)
            .Where(n => !string.IsNullOrWhiteSpace(n))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (names.Count == 0)
            return 0;

        var removed = 0;
        for (var i = shifts.Count - 1; i >= 0; i--)
        {
            var shift = shifts[i];
            if (shift.IsOff || shift.IsPunchCreated || used.Contains(shift))
                continue;
            if (!names.Any(n => NamesMatch(n, shift.EmployeeName)))
                continue;

            var date = ResolveEntryDate(shift, week1Start, weekStartDay);
            if (date < from || date > to)
                continue;

            shifts.RemoveAt(i);
            removed++;
        }

        return removed;
    }

    private async Task<int> RemoveUnmatchedSavedShiftsAsync(
        IReadOnlyList<ParsedPunchRecord> punches,
        string? fallbackEmployeeName,
        List<Employee> employees,
        HashSet<int> usedShiftIds,
        DayOfWeek weekStartDay,
        DateTime? lockedWeekStart)
    {
        // Only delete within an explicit punch-card week. Guessing from "today" can wipe the current roster.
        if (!TryGetConfirmedPunchCoverage(punches, lockedWeekStart, weekStartDay, out var from, out var to))
            return 0;

        var names = punches
            .Select(p => string.IsNullOrWhiteSpace(p.EmployeeName) ? fallbackEmployeeName : p.EmployeeName)
            .Where(n => !string.IsNullOrWhiteSpace(n))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        var removed = 0;
        foreach (var name in names)
        {
            var employee = FindEmployee(employees, name);
            if (employee is null)
                continue;

            var existing = await _shiftRepository.GetByEmployeeRangeAsync(employee.Id, from, to);
            foreach (var shift in existing.Where(s => !usedShiftIds.Contains(s.Id)))
            {
                await _shiftRepository.DeleteByIdAsync(shift.Id);
                removed++;
            }
        }

        return removed;
    }

    private static bool TryGetSearchWindow(
        ParsedPunchRecord punch,
        DateTime? resolved,
        DateTime? lockedWeekStart,
        DayOfWeek weekStartDay,
        out DateTime from,
        out DateTime to)
    {
        from = default;
        to = default;

        if (resolved.HasValue)
        {
            from = resolved.Value.Date;
            to = resolved.Value.Date;
            if (lockedWeekStart.HasValue)
            {
                var weekEnd = lockedWeekStart.Value.AddDays(6);
                if (from < lockedWeekStart.Value || from > weekEnd)
                    return false;
            }

            return true;
        }

        if (punch.PeriodStart.HasValue)
        {
            from = punch.PeriodStart.Value.Date;
            to = (punch.PeriodEnd ?? punch.PeriodStart.Value.AddDays(6)).Date;
            if (to < from)
                (from, to) = (to, from);
            return true;
        }

        if (lockedWeekStart.HasValue)
        {
            from = lockedWeekStart.Value;
            to = lockedWeekStart.Value.AddDays(6);
            return true;
        }

        return false;
    }

    private static bool TryGetConfirmedPunchCoverage(
        IReadOnlyList<ParsedPunchRecord> punches,
        DateTime? lockedWeekStart,
        DayOfWeek weekStartDay,
        out DateTime from,
        out DateTime to)
    {
        from = default;
        to = default;

        var periodStart = punches.Select(p => p.PeriodStart).FirstOrDefault(d => d.HasValue);
        var periodEnd = punches.Select(p => p.PeriodEnd).FirstOrDefault(d => d.HasValue);
        if (periodStart.HasValue)
        {
            from = periodStart.Value.Date;
            to = (periodEnd ?? periodStart.Value.AddDays(6)).Date;
            if (to < from)
                (from, to) = (to, from);
            return true;
        }

        if (lockedWeekStart.HasValue)
        {
            from = lockedWeekStart.Value;
            to = lockedWeekStart.Value.AddDays(6);
            return true;
        }

        var dated = punches.Where(p => p.HasDate).Select(p => p.Date.Date).ToList();
        if (dated.Count == 0)
            return false;

        var weekFrom = RosterParserService.GetWeekStart(dated.Min(), false, weekStartDay);
        var weekTo = weekFrom.AddDays(6);
        from = weekFrom;
        to = weekTo;
        // All explicit dates must fall in the same kitchen week, otherwise skip deletion.
        return dated.All(d => d >= weekFrom && d <= weekTo);
    }

    private static bool TryGetPunchCoverage(
        IReadOnlyList<ParsedPunchRecord> punches,
        DateTime hintStart,
        DayOfWeek weekStartDay,
        out DateTime from,
        out DateTime to)
    {
        from = default;
        to = default;

        var periodStart = punches.Select(p => p.PeriodStart).FirstOrDefault(d => d.HasValue);
        var periodEnd = punches.Select(p => p.PeriodEnd).FirstOrDefault(d => d.HasValue);
        if (periodStart.HasValue)
        {
            from = periodStart.Value.Date;
            to = (periodEnd ?? periodStart.Value.AddDays(6)).Date;
            if (to < from)
                (from, to) = (to, from);
            return true;
        }

        var dates = punches
            .Select(p => ResolvePunchDate(p, hintStart, weekStartDay))
            .Where(d => d.HasValue)
            .Select(d => d!.Value.Date)
            .ToList();
        if (dates.Count == 0)
            return false;

        from = RosterParserService.GetWeekStart(dates.Min(), false, weekStartDay);
        to = dates.Max();
        var weekEnd = from.AddDays(6);
        if (to < weekEnd)
            to = weekEnd;
        return true;
    }

    private static TimeSpan? PunchStart(ParsedPunchRecord punch)
    {
        if (punch.ClockIn.HasValue)
            return punch.ClockIn;
        if (punch.ClockOut.HasValue)
            return InferStartFromOut(punch.ClockOut.Value);
        return null;
    }

    private static int MinutesFromPunchStart(TimeSpan? rosterStart, ParsedPunchRecord punch)
    {
        var punchStart = PunchStart(punch);
        if (!rosterStart.HasValue || punchStart is null)
            return int.MaxValue;

        return MinutesApart(rosterStart, punchStart.Value);
    }

    private static TimeSpan InferStartFromOut(TimeSpan clockOut)
    {
        var start = clockOut - ShiftDefaults.Duration;
        return start < TimeSpan.Zero ? TimeSpan.Zero : start;
    }

    private static DateTime ResolveEntryDate(ParsedRosterEntry entry, DateTime week1Start, DayOfWeek weekStartDay)
    {
        if (entry.SpecificDate.HasValue)
            return entry.SpecificDate.Value.Date;

        var weekStart = entry.WeekNumber > 1
            ? week1Start.Date.AddDays((entry.WeekNumber - 1) * 7)
            : week1Start.Date;
        var offset = ((int)entry.DayOfWeek - (int)weekStartDay + 7) % 7;
        return weekStart.AddDays(offset);
    }

    public static DateTime? ResolvePunchDate(
        ParsedPunchRecord punch,
        DateTime hintStart,
        DayOfWeek weekStartDay = WeekConfig.StartDay)
    {
        if (punch.PeriodStart.HasValue && punch.Weekday.HasValue)
        {
            var end = punch.PeriodEnd ?? punch.PeriodStart.Value.AddDays(6);
            var inPeriod = DateInPeriod(punch.PeriodStart.Value, end, punch.Weekday.Value);
            if (inPeriod.HasValue)
                return inPeriod;
        }

        if (punch.HasDate)
        {
            if (!punch.Weekday.HasValue || punch.Date.DayOfWeek == punch.Weekday.Value)
                return punch.Date.Date;
        }

        if (punch.MonthNumber is >= 1 and <= 12 && punch.Weekday.HasValue)
        {
            DateTime? best = null;
            var bestDistance = int.MaxValue;
            var from = hintStart.Date.AddDays(-45);
            var to = hintStart.Date.AddDays(45);
            for (var d = from; d <= to; d = d.AddDays(1))
            {
                if (d.Month != punch.MonthNumber.Value || d.DayOfWeek != punch.Weekday.Value)
                    continue;

                var distance = Math.Abs((d - hintStart.Date).Days);
                if (distance < bestDistance)
                {
                    best = d;
                    bestDistance = distance;
                }
            }

            if (best.HasValue)
                return best;
        }

        if (punch.Weekday.HasValue)
        {
            var weekStart = RosterParserService.GetWeekStart(hintStart, false, weekStartDay);
            return DateInPeriod(weekStart, weekStart.AddDays(6), punch.Weekday.Value);
        }

        return punch.HasDate ? punch.Date.Date : null;
    }

    public static DateTime? DateInPeriod(DateTime start, DateTime end, DayOfWeek weekday)
    {
        start = start.Date;
        end = end.Date;
        if (end < start)
            (start, end) = (end, start);

        for (var d = start; d <= end; d = d.AddDays(1))
        {
            if (d.DayOfWeek == weekday)
                return d;
        }

        return null;
    }

    private static bool PunchAlignsWithDate(ParsedPunchRecord punch, DateTime shiftDate, DateTime? resolvedDate)
    {
        shiftDate = shiftDate.Date;
        if (resolvedDate.HasValue)
            return shiftDate == resolvedDate.Value.Date;
        if (punch.HasDate)
            return shiftDate == punch.Date.Date;
        if (punch.MonthNumber is >= 1 and <= 12 && punch.Weekday.HasValue)
            return shiftDate.Month == punch.MonthNumber.Value && shiftDate.DayOfWeek == punch.Weekday.Value;
        if (punch.MonthNumber is >= 1 and <= 12)
            return shiftDate.Month == punch.MonthNumber.Value;
        if (punch.Weekday.HasValue)
            return shiftDate.DayOfWeek == punch.Weekday.Value;
        return false;
    }

    private static Employee? FindEmployee(IEnumerable<Employee> employees, string? name) =>
        EmployeeNameMatching.FindBestMatch(employees, e => e.Name, name);

    public static bool NamesMatch(string? left, string? right) =>
        EmployeeNameMatching.Matches(left, right);

    private static int MinutesApart(TimeSpan? left, TimeSpan right)
    {
        if (!left.HasValue)
            return int.MaxValue;

        return (int)Math.Abs((left.Value - right).TotalMinutes);
    }

    private static string InferShiftType(TimeSpan? start)
    {
        if (!start.HasValue)
            return string.Empty;

        return start.Value.Hours >= 15 ? "PM" : "AM";
    }

    private static string NormalizeName(string value) =>
        Regex.Replace(value.Trim(), @"\s+", string.Empty);
}
