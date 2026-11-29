using MyASR.Terms;

namespace MyASR.Tests.Terms;

public class TermMatcherTests
{
    [Test]
    [Arguments("Шлём pacs.008 и MT103", new[] { "pacs.008", "MT103" }, new[] { "pacs.008", "MT103" })]
    [Arguments("пишу на C и на C#", new[] { "C#" }, new[] { "C#" })]
    [Arguments("Node.js-сервис", new[] { "Node.js" }, new[] { "Node.js" })]
    [Arguments("клоб-поле", new[] { "CLOB" }, new string[0])]
    [Arguments("mt103", new[] { "MT103" }, new[] { "MT103" })]
    [Arguments("MT1030", new[] { "MT103" }, new string[0])]
    [Arguments("ЁЛКА и ёлка", new[] { "елка" }, new[] { "елка", "елка" })]
    [Arguments("pacs.008", new[] { "pacs", "pacs.008" }, new[] { "pacs.008" })]
    public async Task Find_ReturnsCanonicalOccurrences(string text, string[] terms, string[] expected)
    {
        await Assert.That(TermMatcher.Find(text, terms).ToArray()).IsEquivalentTo(expected);
    }

    [Test]
    public async Task Find_TermCDoesNotMatchInsideCSharp()
    {
        await Assert.That(TermMatcher.Find("пишу на C# и C++", ["C"]).ToArray()).IsEmpty();
        await Assert.That(TermMatcher.Find("сервис на Node.js и C/C++", ["Node", "C"]).ToArray()).IsEmpty();
    }

    [Test]
    [Arguments("Отправили MT103.", new[] { "MT103" })]
    [Arguments("MT103, затем MT202", new[] { "MT103", "MT202" })]
    [Arguments("это C. А потом C/ и C", new[] { "C", "C", "C" })]
    public async Task Find_SentencePunctuationAfterTerm_StillMatches(string text, string[] expected)
    {
        await Assert.That(TermMatcher.Find(text, ["MT103", "MT202", "C"]).ToArray()).IsEquivalentTo(expected);
    }
}
