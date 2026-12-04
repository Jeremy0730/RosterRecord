using RosterRecord.Models;

namespace RosterRecord.Services;

/// <summary>
/// Pairs punch-card rows with the employee's roster shifts so the roster's estimated times can be
/// replaced by the punched ones.
/// </summary>
public static class PunchMatcher
{
    /// <summary>A punch belongs to a shift if they overlap or start within this window.</summary>
    private static readonly TimeSpan MaxStartGap = TimeSpan.FromHours(3);

    /// <summary>
    /// Dot-matrix weekday codes that the model sometimes confuses. Only used when the printed day
    /// has no fitting roster shift but the look-alike day does.
    /// </summary>
    private static readonly Dictionary<DayOfWeek, DayOfWeek[]> LookAlikes = new()
    {
        [DayOfWeek.Tuesday] = [DayOfWeek.Thursday],
        [DayOfWeek.Thursday] = [DayOfWeek.Tuesday],
        [DayOfWeek.Saturday] = [DayOfWeek.Sunday],
        [DayOfWeek.Sunday] = [DayOfWeek.Saturday],
    };

    /// <summary>The card covers 7 days from its start, so each weekday occurs once.</summary>
    public static DateTime DateFor(DateTime periodStart, DayOfWeek day) =>
        periodStart.Date.AddDays(((int)day - (int)periodStart.DayOfWeek + 7) % 7);

    public static List<PunchMatch> Match(DateTime periodStart, IReadOnlyList<PunchRecord> punches, IReadOnlyList<Shift> shifts)
    {
        var start = periodStart.Date;
        var end = start.AddDays(6);
        var free = shifts.Where(s => s.Date.Date >= start && s.Date.Date <= end).ToList();
        var result = new List<PunchMatch>();

        var ordered = punches
            .OrderBy(p => DateFor(start, p.Day))
            .ThenBy(p => p.In)
            .ToList();

        // Pass 1: punches whose printed day has a fitting shift.
        var pending = new List<PunchRecord>();
        foreach (var punch in ordered)
        {
            var date = DateFor(start, punch.Day);
            var shift = TakeBest(free, date, punch);
            if (shift is null)
                pending.Add(punch);
            else
                result.Add(Build(date, shift, punch, dayCorrected: false));
        }

        // Pass 2: try the look-alike day (e.g. "Th" read as "Tu"), otherwise it's a new shift.
        foreach (var punch in pending)
        {
            var date = DateFor(start, punch.Day);
            Shift? shift = null;
            var corrected = false;
            foreach (var alt in LookAlikes.GetValueOrDefault(punch.Day, Array.Empty<DayOfWeek>()))
            {
                var altDate = DateFor(start, alt);
                shift = TakeBest(free, altDate, punch);
                if (shift is not null)
                {
                    date = altDate;
                    corrected = true;
                    break;
                }
            }

            result.Add(Build(date, shift, punch, corrected));
        }

        foreach (var shift in free)
            result.Add(new PunchMatch { Date = shift.Date.Date, Shift = shift, Kind = PunchMatchKind.NoPunch });

        return result
            .OrderBy(m => m.Date)
            .ThenBy(m => m.Punch?.In ?? m.Shift?.StartTime ?? TimeSpan.Zero)
            .ToList();
    }

    private static PunchMatch Build(DateTime date, Shift? shift, PunchRecord punch, bool dayCorrected)
    {
        var kind = shift is null
            ? PunchMatchKind.New
            : shift.IsVerified && shift.StartTime == punch.In && shift.EndTime == punch.Out
                ? PunchMatchKind.Unchanged
                : PunchMatchKind.Update;
        return new PunchMatch { Date = date, Shift = shift, Punch = punch, Kind = kind, DayCorrected = dayCorrected };
    }

    private static Shift? TakeBest(List<Shift> free, DateTime date, PunchRecord punch)
    {
        var best = free
            .Where(s => s.Date.Date == date && Fits(s, punch))
            .OrderBy(s => Math.Abs((s.StartTime - punch.In).TotalMinutes))
            .FirstOrDefault();
        if (best is not null)
            free.Remove(best);
        return best;
    }

    private static bool Fits(Shift shift, PunchRecord punch)
    {
        var (s0, s1) = Minutes(shift.StartTime, shift.EndTime);
        var (p0, p1) = Minutes(punch.In, punch.Out);
        var overlaps = Math.Min(s1, p1) > Math.Max(s0, p0);
        return overlaps || Math.Abs(s0 - p0) <= MaxStartGap.TotalMinutes;
    }

    private static (double Start, double End) Minutes(TimeSpan start, TimeSpan end)
    {
        var s = start.TotalMinutes;
        var e = end.TotalMinutes;
        if (e <= s)
            e += 24 * 60; // overnight
        return (s, e);
    }
}
