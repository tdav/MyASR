using MyASR.Asr;
using MyASR.Models;
using MyASR.Audio;
using MyASR.Features;

namespace MyASR.Tests.Terms;

using MyASR.Terms;

public class ContextTests
{
    private static readonly TermDictionary Terms = TermDictionary.Parse(TermDictionaryStore.ReadBuiltin());

    [Test]
    [Arguments("Напиши скрипт на питоне.", "Напиши скрипт на Python.")]
    [Arguments("В зоопарке живёт питон.", "В зоопарке живёт питон.")]
    [Arguments("Скачай пакет через нюгет.", "Скачай пакет через NuGet.")]
    [Arguments("Создай проект на авалония.", "Создай проект на Avalonia.")]
    [Arguments("Подключись к постгресу.", "Подключись к PostgreSQL.")]
    [Arguments("Проверь код на си шарп.", "Проверь код на C#.")]
    [Arguments("Отправь сообщение через свифт.", "Отправь сообщение через SWIFT.")]
    [Arguments("Приложение на свифт.", "Приложение на Swift.")]
    [Arguments("Франц Кафка написал роман.", "Франц Кафка написал роман.")]
    [Arguments("Не меняй версию 1.2 и https://example.com/докер", "Не меняй версию 1.2 и https://example.com/докер")]
    [Arguments("Редис в салате. Настрой редис на сервере.", "Редис в салате. Настрой Redis на сервере.")]
    [Arguments("Не меняй `гит` в коде.", "Не меняй `гит` в коде.")]
    [Arguments("Питон ползёт. Установи питон.", "Питон ползёт. Установи Python.")]
    public async Task MeaningAndSpelling(string input, string expected) =>
        await Assert.That(new ContextualSpelling(Terms).Apply(input)).IsEqualTo(expected);

    [Test]
    public async Task RepetitionsAreScopedToOneDictation()
    {
        var spelling = new ContextualSpelling(Terms);
        await Assert.That(spelling.Apply("Установи питон. Снова питон.")).IsEqualTo("Установи Python. Снова Python.");
        await Assert.That(spelling.Apply("Снова питон.")).IsEqualTo("Снова питон.");
    }

    [Test]
    public async Task ExplicitAliasHasPriorityAndToggleIsLive()
    {
        var terms = TermDictionary.Merge(Terms, TermDictionary.Parse("PyTool | питон"));
        bool on = true;
        using var pipeline = new RecognitionPipeline(() => on ? terms : null, () => true, Path.GetTempPath());
        await Assert.That(pipeline.Apply("Установи питон")).IsEqualTo("Установи PyTool");
        on = false;
        await Assert.That(pipeline.Apply("Установи питон")).IsEqualTo("Установи питон");
    }

    [Test]
    public async Task RescoringKeepsNumbersAndNegationsEvenWhenBeamDropsOriginal()
    {
        using var scorer = new ContextRescorer(Path.GetTempPath());
        var beam = new AsrResult("обнови 42", default, default)
        { Candidates = [new("обнови 42", -1, 0), new("не обнови 43", -2, 0)] };
        await Assert.That(scorer.Select(beam, "не обнови 42").Text).IsEqualTo("не обнови 42");
    }

    [Test]
    public async Task WordPieceUsesLongestPrefixAndUnknownFallback()
    {
        var vocab = new Dictionary<string, int> { { "[UNK]", 1 }, { "пи", 2 }, { "пит", 3 }, { "##он", 4 } };
        await Assert.That(MaskedLanguageModel.Encode("питон", vocab)).IsEquivalentTo([3, 4], CollectionOrdering.Matching);
        await Assert.That(MaskedLanguageModel.Encode("питание", vocab)).IsEquivalentTo([1]);
    }

    [Test]
    public async Task LocalIndexFavorsAttestedRussianPhrase()
    {
        var folder = Path.Combine(ModelRoot.Resolve(), "context");
        if (!File.Exists(Path.Combine(folder, "usage.sqlite"))) Skip.Test("Prepare the local context pack");
        using var index = new UsageIndex(Path.Combine(folder, "usage.sqlite"));
        var score = index.Score(["в", "россии"], 1);
        await Assert.That(score).IsGreaterThan(index.Score(["в", "фываыфы"], 1));
    }

    [Test]
    public async Task LocalLanguageModelUsesBothSidesOfTheWord()
    {
        var folder = Path.Combine(ModelRoot.Resolve(), "context", "rubert-tiny");
        if (!File.Exists(Path.Combine(folder, "model.onnx"))) Skip.Test("Prepare RuBERT Tiny");
        using var lm = new MaskedLanguageModel(folder);
        var score = lm.Score(["город", "в", "россии"], 1);
        await Assert.That(double.IsFinite(score)).IsTrue();
        await Assert.That(score).IsNotEqualTo(lm.Score(["был", "в", "россии"], 1));
        await Assert.That(score).IsNotEqualTo(lm.Score(["город", "в", "саду"], 1));
    }

    [Test]
    public async Task RealContextPipelineCanDecodeSilence()
    {
        var model = new ModelPaths(ModelRoot.Resolve(), ModelCatalog.GigaAmV4E2eInt8);
        if (!model.Model.Files.All(f => File.Exists(model.File(f.LocalName)))) Skip.Test("Requires GigaAM v4");
        using var pipeline = new RecognitionPipeline(() => Terms, () => true, Path.Combine(ModelRoot.Resolve(), "context"), "rubert-tiny");
        using var engine = pipeline.Create(model);
        await Assert.That(engine.Transcribe(new float[32000], TimeSpan.FromSeconds(2)).Text.Trim()).IsEqualTo("");
    }
}
