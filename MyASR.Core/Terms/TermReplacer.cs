using System.Text;

namespace MyASR.Terms;

/// <summary>
/// Rewrites aliases to their canonical spelling, using the <see cref="TermMatcher"/> rules
/// (word boundaries, case-insensitive, ё = е, multi-word aliases, longest match wins).
/// A canonical with a Latin letter is also rewritten to its exact spelling («postgresql» → «PostgreSQL»);
/// a Cyrillic-only canonical still takes part in matching (so it wins over a shorter alias inside it)
/// but its text is left as written, and it is reached for rewriting only through its aliases.
/// </summary>
public sealed class TermReplacer
{
    private readonly Dictionary<string, string> needles = new(StringComparer.Ordinal);
    private readonly HashSet<string> keepAsWritten = new(StringComparer.Ordinal);

    public TermReplacer(TermDictionary dictionary)
    {
        ArgumentNullException.ThrowIfNull(dictionary);
        // Canonicals first: text already spelled as some canonical keeps that canonical, which keeps Apply idempotent.
        foreach (var entry in dictionary.Entries)
        {
            var key = TermMatcher.Normalize(entry.Canonical);
            if (needles.TryAdd(key, entry.Canonical) && !HasLatinLetter(entry.Canonical))
                keepAsWritten.Add(key);
        }
        foreach (var entry in dictionary.Entries)
            foreach (var alias in entry.Aliases)
                needles.TryAdd(TermMatcher.Normalize(alias), entry.Canonical);
    }

    public string Apply(string text) => Apply(text, null, []);

    internal string Apply(string text, Func<int,int,string,bool>? allow,
        IReadOnlyList<(int Start,int Length,string Text)> additional)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (needles.Count == 0 || text.Length == 0) return text;

        // Match on the composed form so that hit positions in the haystack are positions in the source.
        var source = text.Normalize();
        var hits = TermMatcher.Match(TermMatcher.Normalize(source), needles);
        if (allow != null) hits.RemoveAll(hit => !allow(hit.Start, hit.Length, hit.Term));
        hits.AddRange(additional);
        hits.Sort((a,b) => a.Start.CompareTo(b.Start));
        if (hits.Count == 0) return text;

        var result = new StringBuilder(source.Length);
        var position = 0;
        foreach (var (start, length, term) in hits)
        {
            result.Append(source, position, start - position);
            if (keepAsWritten.Contains(TermMatcher.Normalize(source.Substring(start, length))))
                result.Append(source, start, length);
            else result.Append(term);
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
