using MyASR.Asr;
using MyASR.Features;
using MyASR.Terms;

namespace MyASR.Tests.Asr;

public class GigaAmPassSelectionTests
{
    private static readonly IReadOnlySet<char> ModelChars = new HashSet<char>("abcdefghijklmnopqrstuvwxyz0123456789 ");
    private static readonly TimeSpan Duration = TimeSpan.FromSeconds(1);

    private sealed class FakeFeatures : IFeatureExtractor
    {
        public float[,] Extract(ReadOnlySpan<float> pcm16kMono) => new float[1, 1];
    }

    private sealed class FakeGreedy : IRnnTDecoder
    {
        public int Calls { get; private set; }
        public AsrResult Decode(float[,] logMelFeatures, TimeSpan audioDuration)
        {
            Calls++;
            return new AsrResult("greedy", audioDuration, TimeSpan.Zero);
        }
        public void Dispose() { }
    }

    private sealed class FakeBeam : IBiasedRnnTDecoder
    {
        public List<ContextGraph> Graphs { get; } = [];
        public AsrResult Decode(float[,] logMelFeatures, TimeSpan audioDuration, ContextGraph graph)
        {
            Graphs.Add(graph);
            return new AsrResult("beam", audioDuration, TimeSpan.Zero);
        }
        public void Dispose() { }
    }

    private static readonly TermDictionary Terms = TermDictionary.Parse("mt103\nswift");

    private static (GigaAmRnnTEngine Engine, FakeGreedy Greedy, FakeBeam Beam) Build(
        bool supportsTermBiasing, Func<TermDictionary?>? terms, bool biasingEnabled = true)
    {
        var greedy = new FakeGreedy();
        var beam = new FakeBeam();
        var engine = new GigaAmRnnTEngine(new FakeFeatures(), greedy, beam, supportsTermBiasing, terms,
            ModelChars, TermBiasing.DefaultBoostPerChar,
            biasingEnabled: biasingEnabled);
        return (engine, greedy, beam);
    }

    [Test]
    public async Task Preview_AlwaysGreedy()
    {
        var (engine, greedy, beam) = Build(supportsTermBiasing: true, () => Terms);

        var text = engine.Transcribe([0f], Duration, DecodePass.Preview).Text;

        await Assert.That(text).IsEqualTo("greedy");
        await Assert.That(greedy.Calls).IsEqualTo(1);
        await Assert.That(beam.Graphs.Count).IsEqualTo(0);
    }

    [Test]
    public async Task Final_TermsDisabled_UsesGreedyAndSameText()
    {
        var (engine, greedy, beam) = Build(supportsTermBiasing: true, () => null);

        var preview = engine.Transcribe([0f], Duration, DecodePass.Preview).Text;
        var final = engine.Transcribe([0f], Duration, DecodePass.Final).Text;
        var plain = ((IAsrEngine)engine).Transcribe([0f], Duration).Text;

        await Assert.That(final).IsEqualTo(preview);
        await Assert.That(plain).IsEqualTo(preview);
        await Assert.That(greedy.Calls).IsEqualTo(3);
        await Assert.That(beam.Graphs.Count).IsEqualTo(0);
    }

    [Test]
    public async Task Final_EmptyDictionary_UsesGreedy()
    {
        var (engine, _, beam) = Build(supportsTermBiasing: true, () => TermDictionary.Empty);

        await Assert.That(engine.Transcribe([0f], Duration, DecodePass.Final).Text).IsEqualTo("greedy");
        await Assert.That(beam.Graphs.Count).IsEqualTo(0);
    }

    [Test]
    public async Task Final_ModelWithoutBiasingSupport_UsesGreedy()
    {
        var (engine, greedy, beam) = Build(supportsTermBiasing: false, () => Terms);

        var text = engine.Transcribe([0f], Duration, DecodePass.Final).Text;

        await Assert.That(text).IsEqualTo("greedy");
        await Assert.That(greedy.Calls).IsEqualTo(1);
        await Assert.That(beam.Graphs.Count).IsEqualTo(0);
    }

    [Test]
    public async Task Final_BiasingDisabledByDefault_UsesGreedy()
    {
        var (engine, greedy, beam) = Build(supportsTermBiasing: true, () => Terms, TermBiasing.EnabledByDefault);

        var text = engine.Transcribe([0f], Duration, DecodePass.Final).Text;

        await Assert.That(TermBiasing.EnabledByDefault).IsFalse();
        await Assert.That(text).IsEqualTo("greedy");
        await Assert.That(greedy.Calls).IsEqualTo(1);
        await Assert.That(beam.Graphs.Count).IsEqualTo(0);
    }

    [Test]
    public async Task Final_BiasingModelWithTerms_UsesBeam()
    {
        var (engine, greedy, beam) = Build(supportsTermBiasing: true, () => Terms);

        var final = engine.Transcribe([0f], Duration, DecodePass.Final).Text;
        var plain = ((IAsrEngine)engine).Transcribe([0f], Duration).Text;

        await Assert.That(final).IsEqualTo("beam");
        await Assert.That(plain).IsEqualTo("beam");
        await Assert.That(greedy.Calls).IsEqualTo(0);
        await Assert.That(beam.Graphs.Count).IsEqualTo(2);
        await Assert.That(beam.Graphs[0].IsEmpty).IsFalse();
    }

    [Test]
    public async Task Final_RebuildsGraphOnlyWhenDictionaryChanges()
    {
        var current = Terms;
        var (engine, _, beam) = Build(supportsTermBiasing: true, () => current);

        engine.Transcribe([0f], Duration, DecodePass.Final);
        engine.Transcribe([0f], Duration, DecodePass.Final);
        current = TermDictionary.Parse("iban");
        engine.Transcribe([0f], Duration, DecodePass.Final);

        await Assert.That(beam.Graphs[1]).IsSameReferenceAs(beam.Graphs[0]);
        await Assert.That(beam.Graphs[2]).IsNotSameReferenceAs(beam.Graphs[0]);
    }
}
