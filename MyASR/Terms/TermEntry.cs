namespace MyASR.Terms;

/// <summary>A canonical term spelling and the alternative spellings that should map to it.</summary>
public sealed record TermEntry(string Canonical, IReadOnlyList<string> Aliases);
