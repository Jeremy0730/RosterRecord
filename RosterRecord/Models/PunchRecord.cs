namespace RosterRecord.Models;

/// <summary>One printed IN/OUT row of a time-clock punch card.</summary>
public class PunchRecord
{
    /// <summary>Weekday printed in front of the IN time (Mo/Tu/…).</summary>
    public DayOfWeek Day { get; set; }

    public TimeSpan In { get; set; }

    public TimeSpan Out { get; set; }

    /// <summary>True when the printed daily total doesn't equal OUT − IN (a digit may be misread).</summary>
    public bool TotalMismatch { get; set; }
}

public class TimecardResult
{
    /// <summary>Handwritten name on the card.</summary>
    public string CardName { get; set; } = string.Empty;

    /// <summary>First day of the handwritten pay period, when readable.</summary>
    public DateTime? PeriodStart { get; set; }

    public List<PunchRecord> Punches { get; set; } = [];

    public string RawText { get; set; } = string.Empty;
}

public enum PunchMatchKind
{
    /// <summary>Roster shift found; its times will be replaced by the punched times.</summary>
    Update,

    /// <summary>Shift already corrected with the same times.</summary>
    Unchanged,

    /// <summary>Punched but not on the roster: a new shift will be added.</summary>
    New,

    /// <summary>Roster shift inside the card's period without a punch: left as an estimate.</summary>
    NoPunch
}

/// <summary>A punch paired with the roster shift it corrects (preview row on the import page).</summary>
public class PunchMatch
{
    public DateTime Date { get; set; }

    public Shift? Shift { get; set; }

    public PunchRecord? Punch { get; set; }

    public PunchMatchKind Kind { get; set; }

    /// <summary>The printed weekday was swapped for a look-alike (Tu↔Th, Sa↔Su) to fit the roster.</summary>
    public bool DayCorrected { get; set; }

    /// <summary>Filled by the page model.</summary>
    public string DayDisplay { get; set; } = string.Empty;

    /// <summary>Filled by the page model.</summary>
    public string Description { get; set; } = string.Empty;

    /// <summary>Filled by the page model.</summary>
    public Color TextColor { get; set; } = Colors.Gray;
}
