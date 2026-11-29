namespace MyASR.Terms;

/// <summary>Immutable set of terms. Text format: <c>canonical [| alias, alias…]</c>, <c>#</c> starts a comment.</summary>
public sealed class TermDictionary
{
    public static readonly TermDictionary Empty = new([]);

    private TermDictionary(IReadOnlyList<TermEntry> entries) => Entries = entries;

    public IReadOnlyList<TermEntry> Entries { get; }

    public static TermDictionary Parse(string text, ICollection<string>? warnings = null)
    {
        ArgumentNullException.ThrowIfNull(text);
        var entries = new List<TermEntry>();
        var lineNumber = 0;
        foreach (var rawLine in text.Split('\n'))
        {
            lineNumber++;
            var line = rawLine.Trim('﻿', '\r', ' ', '\t');
            if (line.Length == 0 || line[0] == '#') continue;

            var separator = line.IndexOf('|');
            var canonical = (separator < 0 ? line : line[..separator]).Trim();
            if (canonical.Length == 0)
            {
                warnings?.Add($"строка {lineNumber}: не указан канон");
                continue;
            }

            var aliases = new List<string>();
            if (separator >= 0)
            {
                foreach (var alias in line[(separator + 1)..].Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                {
                    if (alias.Equals(canonical, StringComparison.OrdinalIgnoreCase)) continue;
                    if (aliases.Exists(a => a.Equals(alias, StringComparison.OrdinalIgnoreCase))) continue;
                    aliases.Add(alias);
                }
            }

            entries.Add(new TermEntry(canonical, aliases));
        }

        return new TermDictionary(Deduplicate(entries));
    }

    /// <summary>Key is the canonical spelling, case-insensitive; a user entry replaces the built-in one entirely.</summary>
    public static TermDictionary Merge(TermDictionary builtin, TermDictionary user)
    {
        ArgumentNullException.ThrowIfNull(builtin);
        ArgumentNullException.ThrowIfNull(user);
        return new TermDictionary(Deduplicate(builtin.Entries.Concat(user.Entries)));
    }

    /// <summary>Later entries replace earlier ones with the same canonical, keeping the first position.</summary>
    private static List<TermEntry> Deduplicate(IEnumerable<TermEntry> entries)
    {
        var result = new List<TermEntry>();
        var index = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in entries)
        {
            if (index.TryGetValue(entry.Canonical, out var position))
            {
                result[position] = entry;
            }
            else
            {
                index[entry.Canonical] = result.Count;
                result.Add(entry);
            }
        }

        return result;
    }
}
