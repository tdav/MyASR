using System.Text;

namespace MyASR.Terms;

/// <summary>
/// Rewrites aliases to their canonical spelling, using the <see cref="TermMatcher"/> rules
/// (word boundaries, case-insensitive, ё = е, multi-word aliases, longest match wins).
/// A canonical with a Latin letter is also rewritten to its exact spelling («postgresql» → «PostgreSQL»);
/// a canonical without one is reached only through its aliases.
/// </summary>
public sealed class TermReplacer
{
    private readonly Dictionary<string, string> needles = new(StringComparer.Ordinal);

    public TermReplacer(TermDictionary dictionary)
    {
        ArgumentNullException.ThrowIfNull(dictionary);
        // Canonicals first: text already spelled as some canonical keeps that canonical, which keeps Apply idempotent.
        foreach (var entry in dictionary.Entries)
            if (HasLatinLetter(entry.Canonical))
                needles.TryAdd(TermMatcher.Normalize(entry.Canonical), entry.Canonical);
        foreach (var entry in dictionary.Entries)
            foreach (var alias in entry.Aliases)
                needles.TryAdd(TermMatcher.Normalize(alias), entry.Canonical);
    }

    public string Apply(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (needles.Count == 0 || text.Length == 0) return text;

        // Match on the composed form so that hit positions in the haystack are positions in the source.
        var source = text.Normalize();
        var hits = TermMatcher.Match(TermMatcher.Normalize(source), needles);
        if (hits.Count == 0) return text;

        var result = new StringBuilder(source.Length);
        var position = 0;
        foreach (var (start, length, term) in hits)
        {
            result.Append(source, position, start - position).Append(term);
            position = start + length;
        }
        return result.Append(source, position, source.Length - position).ToString();
    }

    private static bool HasLatinLetter(string value)
    {
        foreach (var c in value)
            if (c is >= 'a' and <= 'z' or >= 'A' and <= 'Z') return true;
        return false;
    }
}
