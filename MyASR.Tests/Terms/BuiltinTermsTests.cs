using MyASR.Terms;

namespace MyASR.Tests.Terms;

public class BuiltinTermsTests
{
    [Test]
    public async Task Builtin_ParsesWithoutWarnings()
    {
        var warnings = new List<string>();
        var dictionary = TermDictionary.Parse(TermDictionaryStore.ReadBuiltin(), warnings);

        await Assert.That(warnings.Count).IsEqualTo(0);
        await Assert.That(dictionary.Entries.Count).IsGreaterThan(500);
    }

    [Test]
    public async Task Builtin_HasNoDuplicateCanonicals()
    {
        // TermDictionary.Parse merges duplicates silently, so count the raw lines instead.
        var canonicals = TermDictionaryStore.ReadBuiltin()
            .Split('\n')
            .Select(line => line.Trim('﻿', '\r', ' ', '\t'))
            .Where(line => line.Length > 0 && line[0] != '#')
            .Select(line => (line.Contains('|') ? line[..line.IndexOf('|')] : line).Trim())
            .ToList();
        var duplicates = canonicals
            .GroupBy(c => c, StringComparer.OrdinalIgnoreCase)
            .Where(g => g.Count() > 1)
            .Select(g => g.Key)
            .ToArray();

        await Assert.That(duplicates.Length).IsEqualTo(0);
    }

    [Test]
    [Arguments("MT103")]
    [Arguments("pacs.008")]
    [Arguments("camt.053")]
    [Arguments("CLOB")]
    [Arguments("BIC")]
    [Arguments("IBAN")]
    [Arguments("UETR")]
    public async Task Builtin_ContainsCoreSwiftTerms(string term)
    {
        var dictionary = TermDictionary.Parse(TermDictionaryStore.ReadBuiltin());

        await Assert.That(dictionary.Entries.Any(e => e.Canonical.Equals(term, StringComparison.OrdinalIgnoreCase))).IsTrue();
    }

    [Test]
    public async Task Builtin_AliasesAreAtLeastThreeChars()
    {
        var dictionary = TermDictionary.Parse(TermDictionaryStore.ReadBuiltin());
        var tooShort = dictionary.Entries.SelectMany(e => e.Aliases).Where(a => a.Length < 3).ToArray();

        await Assert.That(tooShort.Length).IsEqualTo(0);
    }
}
