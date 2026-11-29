using MyASR.Terms;

namespace MyASR.Tests.Terms;

public class TermDictionaryTests
{
    [Test]
    public async Task Parse_CanonicalWithAliases()
    {
        var dictionary = TermDictionary.Parse("pacs.008 | пакс 008, пакс ноль ноль восемь\nCLOB");

        await Assert.That(dictionary.Entries.Count).IsEqualTo(2);
        await Assert.That(dictionary.Entries[0].Canonical).IsEqualTo("pacs.008");
        await Assert.That(dictionary.Entries[0].Aliases.ToArray()).IsEquivalentTo(new[] { "пакс 008", "пакс ноль ноль восемь" });
        await Assert.That(dictionary.Entries[1].Canonical).IsEqualTo("CLOB");
        await Assert.That(dictionary.Entries[1].Aliases.Count).IsEqualTo(0);
    }

    [Test]
    public async Task Parse_CommentsBlankBomCrlf()
    {
        var dictionary = TermDictionary.Parse("﻿# comment\r\n\r\n  MT103  | эм ти 103 \r\n   \r\nNode.js\r\n");

        await Assert.That(dictionary.Entries.Select(e => e.Canonical).ToArray()).IsEquivalentTo(new[] { "MT103", "Node.js" });
        await Assert.That(dictionary.Entries[0].Aliases.ToArray()).IsEquivalentTo(new[] { "эм ти 103" });
    }

    [Test]
    public async Task Parse_AliasEqualToCanonical_Dropped()
    {
        var dictionary = TermDictionary.Parse("CLOB | clob, клоб");

        await Assert.That(dictionary.Entries[0].Aliases.ToArray()).IsEquivalentTo(new[] { "клоб" });
    }

    [Test]
    public async Task Parse_MissingCanonical_WarnsAndSkips()
    {
        var warnings = new List<string>();

        var dictionary = TermDictionary.Parse("CLOB\n| x\nMT103", warnings);

        await Assert.That(dictionary.Entries.Count).IsEqualTo(2);
        await Assert.That(warnings.Count).IsEqualTo(1);
        await Assert.That(warnings[0]).StartsWith("строка 2:");
    }

    [Test]
    public async Task Merge_UserOverridesBuiltinCaseInsensitive()
    {
        var builtin = TermDictionary.Parse("CLOB | клоб\nMT103");
        var user = TermDictionary.Parse("clob | блоб\nSWIFT");

        var merged = TermDictionary.Merge(builtin, user);

        await Assert.That(merged.Entries.Select(e => e.Canonical).ToArray()).IsEquivalentTo(new[] { "clob", "MT103", "SWIFT" });
        await Assert.That(merged.Entries.Single(e => e.Canonical == "clob").Aliases.ToArray()).IsEquivalentTo(new[] { "блоб" });
    }
}
