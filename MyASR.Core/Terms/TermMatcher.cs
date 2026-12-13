namespace MyASR.Terms;

/// <summary>Finds canonical terms in text: case-insensitive, ё = е, bounded by non-letter/digit characters.</summary>
public static class TermMatcher
{
    /// <summary>Returns the canonical spelling for every occurrence, in text order. Longer terms win overlaps.</summary>
    public static IReadOnlyList<string> Find(string text, IReadOnlyCollection<string> canonicalTerms)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(canonicalTerms);
        var needles = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var term in canonicalTerms)
            needles.TryAdd(Normalize(term), term);
        return Match(Normalize(text), needles).Select(hit => hit.Term).ToList();
    }

    /// <summary>
    /// Non-overlapping occurrences of the normalized needles in a normalized haystack, in text order.
    /// At one position the longer needle wins; a hit that starts inside an earlier hit is dropped.
    /// </summary>
    internal static List<(int Start, int Length, string Term)> Match(
        string haystack, IReadOnlyDictionary<string, string> needleToTerm)
    {
        var hits = new List<(int Start, int Length, string Term)>();
        foreach (var (needle, term) in needleToTerm)
        {
            if (needle.Length == 0) continue;
            for (var at = haystack.IndexOf(needle, StringComparison.Ordinal); at >= 0;
                 at = haystack.IndexOf(needle, at + 1, StringComparison.Ordinal))
            {
                if ((at == 0 || IsBoundary(haystack[at - 1])) && IsRightBoundary(haystack, at + needle.Length))
                    hits.Add((at, needle.Length, term));
            }
        }
        hits.Sort((a, b) => a.Start != b.Start ? a.Start.CompareTo(b.Start) : b.Length.CompareTo(a.Length));
        var result = new List<(int Start, int Length, string Term)>();
        var covered = 0;
        foreach (var hit in hits)
        {
            if (hit.Start < covered) continue;
            result.Add(hit);
            covered = hit.Start + hit.Length;
        }
        return result;
    }

    /// <summary>The single boundary rule: any character that is not a letter or digit.</summary>
    internal static bool IsBoundary(char c) => !char.IsLetterOrDigit(c);

    /// <summary>
    /// The end of a match: a boundary that does not continue a symbol term. «C» is not a match inside
    /// «C#» or «C++», and «Node» is not one inside «Node.js», while «MT103.» and «MT103, …» still match.
    /// </summary>
    internal static bool IsRightBoundary(string haystack, int end)
    {
        if (end == haystack.Length) return true;
        var next = haystack[end];
        if (!IsBoundary(next) || next is '#' or '+') return false;
        if (next is '.' or '/' && end + 1 < haystack.Length && char.IsLetterOrDigit(haystack[end + 1])) return false;
        return true;
    }

    /// <summary>The comparison form of a term: composed, lower case, ё = е.</summary>
    public static string Normalize(string value) =>
        value.Normalize().ToLowerInvariant().Replace('ё', 'е');
}
