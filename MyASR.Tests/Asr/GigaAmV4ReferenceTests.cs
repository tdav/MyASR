using System.Text.Json;
using MyASR.Asr;
using MyASR.Audio;
using MyASR.Features;
using MyASR.Models;
using MyASR.Terms;

namespace MyASR.Tests.Asr;

/// <summary>
/// Pins the C# GigaAM-v4 e2e pipeline to the PyTorch model (tools/generate_gigaam_v4_reference.py):
/// mel features, fp32 greedy decode and int8 text on Assets/gigaam_example.wav.
/// </summary>
public class GigaAmV4ReferenceTests
{
    private const string AudioFile = "gigaam_example.wav";
    private const string ReferenceFile = "gigaam_v4_reference.json";

    [Test]
    public async Task Mel_MatchesTorchPreprocessor()
    {
        var reference = LoadReference();
        var mel = new MelSpectrogramExtractor().Extract(LoadAudio());

        await Assert.That(mel.GetLength(1)).IsEqualTo(reference.MelShape[1]);
        await Assert.That(mel.GetLength(0)).IsEqualTo(reference.MelShape[0]);

        var maxDiff = 0f;
        for (var t = 0; t < reference.Mel.Length; t++)
            for (var m = 0; m < reference.Mel[t].Length; m++)
                maxDiff = Math.Max(maxDiff, Math.Abs(mel[t, m] - reference.Mel[t][m]));

        await Assert.That(maxDiff).IsLessThanOrEqualTo(1e-3f);
    }

    [Test]
    public async Task Fp32_TokensMatchTorch()
    {
        var model = ModelCatalog.GigaAmV4E2eFp32;
        var paths = OpenOrSkip(model);
        var reference = LoadReference();
        var vocab = Vocabulary.Load(paths.File(GigaAmFiles.Vocab));
        var pcm = LoadAudio();

        using var engine = GigaAmRnnTEngine.Create(paths);
        var text = engine.Transcribe(pcm, TimeSpan.FromSeconds(pcm.Length / 16000.0)).Text.Trim();

        // The engine exposes text only, so the torch token ids are compared through the
        // same vocabulary decode (identical ids give identical text).
        await Assert.That(text).IsEqualTo(vocab.Decode(reference.Tokens).Trim());
        await Assert.That(text).IsEqualTo(reference.Text.Trim());
    }

    [Test]
    public async Task Int8_TextCloseToTorch()
    {
        var model = ModelCatalog.GigaAmV4E2eInt8;
        var paths = OpenOrSkip(model);
        var reference = LoadReference();
        var pcm = LoadAudio();

        using var engine = GigaAmRnnTEngine.Create(paths);
        var text = engine.Transcribe(pcm, TimeSpan.FromSeconds(pcm.Length / 16000.0)).Text.Trim();

        var want = reference.Text.Trim();
        var cer = EditDistance(text, want) / (double)want.Length;
        await Assert.That(cer).IsLessThanOrEqualTo(0.02);
    }

    [Test]
    public async Task Int8_Beam_MatchesGreedyOnTermFreeClip()
    {
        var paths = OpenOrSkip(ModelCatalog.GigaAmV4E2eInt8);
        var vocab = Vocabulary.Load(paths.File(GigaAmFiles.Vocab));
        using var network = new OnnxRnnTNetwork(paths.File(GigaAmFiles.Encoder),
            paths.File(GigaAmFiles.Decoder), paths.File(GigaAmFiles.Joint), vocab.BlankIndex);
        var maxSymbols = paths.Model.MaxSymbolsPerStep;
        var mel = new MelSpectrogramExtractor().Extract(LoadAudio());
        var duration = TimeSpan.FromSeconds(1);

        var greedy = new RnnTGreedyDecoder(network, vocab, maxSymbols).Decode(mel, duration).Text;
        var beam = new RnnTBeamDecoder(network, vocab, TermBiasing.DefaultBeamWidth, maxSymbols);
        var empty = ContextGraph.Build([], vocab.Characters(), TermBiasing.DefaultBoostPerChar);
        var builtin = ContextGraph.Build(
            TermDictionary.Parse(TermDictionaryStore.ReadBuiltin()).Entries.Select(e => e.Canonical),
            vocab.Characters(), TermBiasing.DefaultBoostPerChar);

        await Assert.That(builtin.IsEmpty).IsFalse();
        await Assert.That(beam.Decode(mel, duration, empty).Text).IsEqualTo(greedy);
        // No term is spoken here, so biasing must not change a single word (WER 0 against greedy).
        await Assert.That(Words(beam.Decode(mel, duration, builtin).Text)).IsEqualTo(Words(greedy));
    }

    // Same word normalization as tools/AsrEval: punctuation does not count towards WER.
    private static string Words(string text) => string.Join(' ',
        System.Text.RegularExpressions.Regex.Matches(
            text.Normalize().ToLowerInvariant().Replace('ё', 'е'), @"[\p{L}\p{Nd}]+").Select(m => m.Value));

    private static ModelPaths OpenOrSkip(ModelDescriptor model)
    {
        var paths = new ModelPaths(ModelRoot.Resolve(), model);
        if (!model.Files.All(file => File.Exists(paths.File(file.LocalName))))
            Skip.Test($"Requires local {model.Id} model files.");
        return paths;
    }

    private static float[] LoadAudio() =>
        WavReader.ReadMono16kFloat(Path.Combine(AppContext.BaseDirectory, "Assets", AudioFile));

    private static Reference LoadReference()
    {
        using var stream = File.OpenRead(Path.Combine(AppContext.BaseDirectory, "Assets", ReferenceFile));
        return JsonSerializer.Deserialize<Reference>(stream)!;
    }

    private static int EditDistance(string a, string b)
    {
        var row = Enumerable.Range(0, b.Length + 1).ToArray();
        for (var i = 1; i <= a.Length; i++)
        {
            var diagonal = row[0];
            row[0] = i;
            for (var j = 1; j <= b.Length; j++)
            {
                var above = row[j];
                row[j] = Math.Min(Math.Min(row[j] + 1, row[j - 1] + 1), diagonal + (a[i - 1] == b[j - 1] ? 0 : 1));
                diagonal = above;
            }
        }
        return row[b.Length];
    }

    private sealed record Reference(
        [property: System.Text.Json.Serialization.JsonPropertyName("mel_shape")] int[] MelShape,
        [property: System.Text.Json.Serialization.JsonPropertyName("mel")] float[][] Mel,
        [property: System.Text.Json.Serialization.JsonPropertyName("tokens")] int[] Tokens,
        [property: System.Text.Json.Serialization.JsonPropertyName("text")] string Text);
}
