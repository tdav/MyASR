using MyASR.Terms;

namespace MyASR.Tests.Terms;

public class TermReplacerTests
{
    private static string Apply(string dictionary, string text) =>
        new TermReplacer(TermDictionary.Parse(dictionary)).Apply(text);

    [Test]
    public async Task Apply_AliasToCanonical()
    {
        await Assert.That(Apply("Docker | докер", "отправь в докер")).IsEqualTo("отправь в Docker");
    }

    [Test]
    public async Task Apply_CanonicalCaseNormalized()
    {
        await Assert.That(Apply("PostgreSQL | постгрес", "postgresql")).IsEqualTo("PostgreSQL");
    }

    [Test]
    public async Task Apply_AliasInsideLongerWord_IsNotReplaced()
    {
        await Assert.That(Apply("Docker | докер", "докерный образ")).IsEqualTo("докерный образ");
    }

    [Test]
    public async Task Apply_YoEqualsYe()
    {
        await Assert.That(Apply("Jenkins | жёлтый сервер", "запусти желтый сервер")).IsEqualTo("запусти Jenkins");
        await Assert.That(Apply("Jenkins | желтый сервер", "запусти ЖЁЛТЫЙ сервер")).IsEqualTo("запусти Jenkins");
    }

    [Test]
    public async Task Apply_MultiWordAlias()
    {
        await Assert.That(Apply("pacs.008 | факт номер восемь", "отправь факт номер восемь сегодня"))
            .IsEqualTo("отправь pacs.008 сегодня");
    }

    [Test]
    public async Task Apply_LongestMatchWins()
    {
        await Assert.That(Apply("MT | эм тэ\nMT103 | эм тэ сто три", "шлём эм тэ сто три")).IsEqualTo("шлём MT103");
    }

    [Test]
    public async Task Apply_IsIdempotent()
    {
        var replacer = new TermReplacer(TermDictionary.Parse(
            "Docker | докер\nPostgreSQL | постгрес\npacs.008 | факт номер восемь\nСистема быстрых платежей | сбп"));
        var once = replacer.Apply("докер и postgresql, факт номер восемь через сбп");

        await Assert.That(once).IsEqualTo("Docker и PostgreSQL, pacs.008 через Система быстрых платежей");
        await Assert.That(replacer.Apply(once)).IsEqualTo(once);
    }

    [Test]
    public async Task Apply_EmptyDictionary_ReturnsInput()
    {
        await Assert.That(new TermReplacer(TermDictionary.Empty).Apply("докер postgresql")).IsEqualTo("докер postgresql");
    }

    [Test]
    public async Task Apply_CyrillicCanonical_NotCaseRewritten()
    {
        const string dictionary = "Система быстрых платежей | сбп";

        await Assert.That(Apply(dictionary, "через систему быстрых платежей и система быстрых платежей"))
            .IsEqualTo("через систему быстрых платежей и система быстрых платежей");
        await Assert.That(Apply(dictionary, "через сбп")).IsEqualTo("через Система быстрых платежей");
    }

    [Test]
    public async Task Apply_ShortTermInsideLongerSymbolTerm_NotReplaced()
    {
        await Assert.That(Apply("C | си", "пишу на c# и c++")).IsEqualTo("пишу на c# и c++");
        await Assert.That(Apply("Node | нод", "сервис на node.js")).IsEqualTo("сервис на node.js");
    }

    [Test]
    public async Task Apply_SentencePunctuationAfterTerm_StillReplaced()
    {
        await Assert.That(Apply("MT103 | эм тэ сто три", "шлём mt103. Потом эм тэ сто три, ага"))
            .IsEqualTo("шлём MT103. Потом MT103, ага");
    }

    [Test]
    public async Task Apply_BuiltinCanonicals_AreLeftAsIs()
    {
        var builtin = TermDictionary.Parse(TermDictionaryStore.ReadBuiltin());
        var replacer = new TermReplacer(builtin);
        var changed = builtin.Entries
            .Select(e => e.Canonical)
            .Where(canonical => replacer.Apply(canonical) != canonical)
            .ToArray();

        await Assert.That(changed).IsEmpty();
    }

    [Test]
    public async Task Apply_AliasInsideCyrillicCanonical_NotDuplicated()
    {
        await Assert.That(Apply("Банк России | банк", "в банк россии")).IsEqualTo("в банк россии");
    }

    [Test]
    public async Task Apply_IsIdempotent_WithCyrillicCanonicalAndWordAlias()
    {
        var replacer = new TermReplacer(TermDictionary.Parse("Банк России | банк"));
        var once = replacer.Apply("в банк и в банк россии");

        await Assert.That(once).IsEqualTo("в Банк России и в банк россии");
        await Assert.That(replacer.Apply(once)).IsEqualTo(once);
    }
}
