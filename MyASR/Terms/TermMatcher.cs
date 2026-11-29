namespace MyASR.Terms;

/// <summary>Finds canonical terms in text: case-insensitive, ё = е, bounded by non-letter/digit characters.</summary>
public static class TermMatcher
{
    /// <summary>Returns the canonical spelling for every occurrence, in text order. Longer terms win overlaps.</summary>
    public static IReadOnlyList<string> Find(string text, IReadOnlyCollection<string> canonicalTerms)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(canonicalTerms);
        var haystack = Normalize(text);
        var hits = new List<(int Start, int Length, string Term)>();
        foreach (var term in canonicalTerms)
        {
            var needle = Normalize(term);
            if (needle.Length == 0) continue;
            for (var at = haystack.IndexOf(needle, StringComparison.Ordinal); at >= 0;
                 at = haystack.IndexOf(needle, at + 1, StringComparison.Ordinal))
            {
                var end = at + needle.Length;
                if ((at == 0 || IsBoundary(haystack[at - 1])) && (end == haystack.Length || IsBoundary(haystack[end])))
                    hits.Add((at, needle.Length, term));
            }
        }
        hits.Sort((a, b) => a.Start != b.Start ? a.Start.CompareTo(b.Start) : b.Length.CompareTo(a.Length));
        var result = new List<string>();
        var covered = 0;
        foreach (var hit in hits)
        {
            if (hit.Start < covered) continue;
            result.Add(hit.Term);
            covered = hit.Start + hit.Length;
        }
        return result;
    }

    /// <summary>The single boundary rule: any character that is not a letter or digit.</summary>
    internal static bool IsBoundary(char c) => !char.IsLetterOrDigit(c);

    internal static string Normalize(string value) =>
        value.Normalize().ToLowerInvariant().Replace('ё', 'е');
}
