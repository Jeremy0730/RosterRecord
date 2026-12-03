using System.Text.RegularExpressions;

namespace RosterRecord.Services;

/// <summary>
/// Kitchen roster / punch cards only need the first name. Last names and OCR suffixes
/// (e.g. "Alisa AI") are stripped so the same person is never stored twice.
/// </summary>
public static class EmployeeNameMatching
{
    public static bool Matches(string? left, string? right)
    {
        if (string.IsNullOrWhiteSpace(left) || string.IsNullOrWhiteSpace(right))
            return false;

        var firstLeft = FirstName(left);
        var firstRight = FirstName(right);
        return !string.IsNullOrEmpty(firstLeft)
               && firstLeft.Equals(firstRight, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>First whitespace-separated token; used as the stored employee identity.</summary>
    public static string FirstName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
            return string.Empty;

        var parts = name.Trim().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        return parts.Length == 0 ? string.Empty : parts[0];
    }

    /// <summary>Strip last name / OCR suffixes for storage and matching.</summary>
    public static string NormalizeRecognizedName(string? name) => FirstName(name);

    public static string Compact(string value) =>
        Regex.Replace(value.Trim(), @"\s+", string.Empty);

    /// <summary>When merging duplicates, keep a single first-name form.</summary>
    public static string PreferCanonical(string? left, string? right)
    {
        var a = NormalizeRecognizedName(left);
        var b = NormalizeRecognizedName(right);
        if (a.Length == 0) return b;
        if (b.Length == 0) return a;

        // Prefer the casing that looks more like a proper name (more lowercase letters after first).
        var scoreA = CasingScore(a);
        var scoreB = CasingScore(b);
        if (scoreA != scoreB)
            return scoreA >= scoreB ? a : b;
        return a.Length >= b.Length ? a : b;
    }

    public static string FirstNameKey(string? name) =>
        FirstName(name).ToUpperInvariant();

    public static T? FindBestMatch<T>(IEnumerable<T> items, Func<T, string> nameSelector, string? query)
    {
        if (string.IsNullOrWhiteSpace(query))
            return default;

        var list = items.ToList();
        var key = FirstNameKey(query);
        if (string.IsNullOrEmpty(key))
            return default;

        var matches = list
            .Where(i => FirstNameKey(nameSelector(i)) == key)
            .ToList();
        if (matches.Count == 0)
            return default;

        // Prefer an already-normalized first-name record over a leftover full name.
        return matches
            .OrderBy(i => TokenCount(nameSelector(i)))
            .ThenBy(i => nameSelector(i).Length)
            .First();
    }

    private static int TokenCount(string name) =>
        name.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length;

    private static int CasingScore(string name)
    {
        if (name.Length == 0) return 0;
        var score = 0;
        if (char.IsUpper(name[0])) score += 2;
        score += name.Skip(1).Count(char.IsLower);
        return score;
    }
}
