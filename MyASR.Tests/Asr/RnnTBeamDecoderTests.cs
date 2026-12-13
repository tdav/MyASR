using MyASR.Asr;
using MyASR.Terms;

namespace MyASR.Tests.Asr;

public class RnnTBeamDecoderTests
{
    // ids: 0 "▁a", 1 "b", 2 "c", 3 "x", 4 blank
    private const int A = 0, B = 1, C = 2, X = 3, Blank = 4;
    private static readonly IReadOnlySet<char> ModelChars = new HashSet<char> { ' ', 'a', 'b', 'c', 'x' };

    private static Vocabulary MakeVocab()
    {
        var path = Path.Combine(Path.GetTempPath(), $"vocab-{Guid.NewGuid():N}.txt");
        File.WriteAllLines(path, ["▁a 0", "b 1", "c 2", "x 3", "<blk> 4"]);
        try { return Vocabulary.Load(path); }
        finally { File.Delete(path); }
    }

    private static float[] Logits(params (int Id, float Value)[] peaks)
    {
        var logits = new float[5];
        foreach (var (id, value) in peaks) logits[id] = value;
        return logits;
    }

    private static float[] Peak(int id) => Logits((id, 8f));

    private static ContextGraph Graph(params string[] terms) =>
        ContextGraph.Build(terms, ModelChars, TermBiasing.DefaultBoostPerChar);

    // frame 0: "a"; frame 1: "x" (3.3) narrowly beats "b" (3.0); frame 2: "c".
    private static FakeRnnTNetwork AmbiguousNetwork() => new(Blank, 3, (frame, last) => (frame, last) switch
    {
        (0, Blank) => Peak(A),
        (1, A) => Logits((B, 3.0f), (X, 3.3f)),
        (2, B) or (2, X) => Peak(C),
        _ => Peak(Blank)
    });

    private static string Decode(FakeRnnTNetwork network, ContextGraph graph) =>
        new RnnTBeamDecoder(network, MakeVocab(), beamWidth: 4, maxSymbolsPerStep: 5)
            .Decode(new float[1, 1], TimeSpan.FromSeconds(1), graph).Text;

    [Test]
    public async Task Beam_AlternativesAreUniqueSortedAndIncludeSeparateBonuses()
    {
        var decoder = new RnnTBeamDecoder(AmbiguousNetwork(),MakeVocab());
        var result = decoder.Decode(new float[1,1],TimeSpan.FromSeconds(1),Graph("abc"));
        await Assert.That(result.Candidates[0].Text).IsEqualTo(result.Text);
        await Assert.That(result.Candidates[0].TermBonus).IsGreaterThan(0f);
        await Assert.That(result.Candidates.Select(x=>x.Text).Distinct().Count()).IsEqualTo(result.Candidates.Count);
        await Assert.That(result.Candidates.SequenceEqual(result.Candidates.OrderByDescending(x=>x.Score))).IsTrue();
    }

    [Test]
    public async Task Beam_ClearAcoustics_MatchesGreedy()
    {
        // Two tokens in frame 0, one in frame 2, nothing in frame 1.
        Func<int, int, float[]> logits = (frame, last) => (frame, last) switch
        {
            (0, Blank) => Peak(A),
            (0, A) => Peak(B),
            (2, B) => Peak(C),
            _ => Peak(Blank)
        };
        var greedy = new RnnTGreedyDecoder(new FakeRnnTNetwork(Blank, 3, logits), MakeVocab(), maxSymbolsPerStep: 5)
            .Decode(new float[1, 1], TimeSpan.FromSeconds(1)).Text;

        var withoutTerms = Decode(new FakeRnnTNetwork(Blank, 3, logits), Graph());
        var withTerms = Decode(new FakeRnnTNetwork(Blank, 3, logits), Graph("ax"));

        await Assert.That(greedy).IsEqualTo(" abc");
        await Assert.That(withoutTerms).IsEqualTo(greedy);
        await Assert.That(withTerms).IsEqualTo(greedy);
    }

    [Test]
    public async Task Beam_AmbiguousAcoustics_BoostPicksTerm()
    {
        var greedy = new RnnTGreedyDecoder(AmbiguousNetwork(), MakeVocab(), maxSymbolsPerStep: 5)
            .Decode(new float[1, 1], TimeSpan.FromSeconds(1)).Text;

        await Assert.That(greedy).IsEqualTo(" axc");
        await Assert.That(Decode(AmbiguousNetwork(), Graph())).IsEqualTo(" axc");
        await Assert.That(Decode(AmbiguousNetwork(), Graph("abc"))).IsEqualTo(" abc");
    }

    [Test]
    public async Task Beam_UnfinishedTerm_GetsNoNetBonus()
    {
        // "abc" is only a prefix of the term: its bonus is refunded at the end, so acoustics decide.
        await Assert.That(Decode(AmbiguousNetwork(), Graph("abcd"))).IsEqualTo(" axc");
    }

    // Prediction output carries (last token, number of Predict steps behind it), so the joint can
    // tell whether the leading blank was fed into the LSTM state the way the greedy loop does.
    private sealed class DepthNetwork : IRnnTNetwork
    {
        public int BlankIndex => Blank;
        public int EncoderFrames(float[,] mel, out float[][] frames)
        {
            frames = [[0f]];
            return 1;
        }
        public RnnTState InitialState() => new([0f], [0f]);
        public (float[] pred, RnnTState next) Predict(int token, RnnTState state) =>
            ([token, state.C[0] + 1], new RnnTState([token], [state.C[0] + 1]));
        public float[] Joint(float[] encFrame, float[] pred) => ((int)pred[0], (int)pred[1]) switch
        {
            (Blank, 1) => Peak(A),
            (A, 2) => Peak(B),
            _ => Peak(Blank)
        };
        public void Dispose() { }
    }

    [Test]
    public async Task Beam_PredictionStateMatchesGreedy()
    {
        var greedy = new RnnTGreedyDecoder(new DepthNetwork(), MakeVocab(), maxSymbolsPerStep: 5)
            .Decode(new float[1, 1], TimeSpan.FromSeconds(1)).Text;
        var beam = new RnnTBeamDecoder(new DepthNetwork(), MakeVocab(), beamWidth: 4, maxSymbolsPerStep: 5)
            .Decode(new float[1, 1], TimeSpan.FromSeconds(1), Graph()).Text;

        await Assert.That(greedy).IsEqualTo(" ab");
        await Assert.That(beam).IsEqualTo(greedy);
    }

    // The state carries an id of the whole token sequence, so the test sees each sequence's Predict calls.
    private sealed class SequenceNetwork(int frameCount, Func<int, int, float[]> logitsFor) : IRnnTNetwork
    {
        private readonly Dictionary<(int Parent, int Token), int> ids = [];
        public Dictionary<int, int> PredictsPerSequence { get; } = [];
        public int BlankIndex => Blank;
        public int EncoderFrames(float[,] mel, out float[][] frames)
        {
            frames = new float[frameCount][];
            for (var i = 0; i < frameCount; i++) frames[i] = [i];
            return frameCount;
        }
        public RnnTState InitialState() => new([0f], [0f]);
        public (float[] pred, RnnTState next) Predict(int token, RnnTState state)
        {
            var key = ((int)state.H[0], token);
            if (!ids.TryGetValue(key, out var id)) ids[key] = id = ids.Count + 1;
            PredictsPerSequence[id] = PredictsPerSequence.GetValueOrDefault(id) + 1;
            return ([token], new RnnTState([id], [0f]));
        }
        public float[] Joint(float[] encFrame, float[] pred) => logitsFor((int)encFrame[0], (int)pred[0]);
        public void Dispose() { }
    }

    [Test]
    public async Task Beam_PrunedAncestor_ReusedWhenPathIsRebuilt()
    {
        // Frame 0 ends with "a" and "axc" in a width-2 beam while "ax" (weak blank) is pruned.
        // Frame 1 rebuilds a -> x -> c: it must reach the same nodes, not a second copy of "axc".
        var network = new SequenceNetwork(2, (frame, last) => (frame, last) switch
        {
            (0, Blank) => Peak(A),
            (_, A) => Logits((Blank, 2.0f), (X, 2.2f)),
            (_, X) => Peak(C),
            _ => Peak(Blank)
        });
        var text = new RnnTBeamDecoder(network, MakeVocab(), beamWidth: 2, maxSymbolsPerStep: 5)
            .Decode(new float[1, 1], TimeSpan.FromSeconds(1), Graph()).Text;

        await Assert.That(text).IsEqualTo(" axc");
        await Assert.That(network.PredictsPerSequence.Values.Max()).IsEqualTo(1);
    }

    [Test]
    public async Task Beam_CapsSymbolsPerFrame()
    {
        var network = new FakeRnnTNetwork(Blank, 2, (_, _) => Peak(B));
        var text = new RnnTBeamDecoder(network, MakeVocab(), beamWidth: 4, maxSymbolsPerStep: 2)
            .Decode(new float[1, 1], TimeSpan.FromSeconds(1), Graph()).Text;

        await Assert.That(text).IsEqualTo("bbbb");
    }

    [Test]
    public async Task Beam_RepeatedPrefix_PredictsOncePerSequence()
    {
        // Frame 0 emits "a"; frames 1-3 only re-join "a" (greedy would run Predict 5 times).
        var network = new FakeRnnTNetwork(Blank, 4, (_, last) => last == Blank ? Peak(A) : Peak(Blank));
        var text = new RnnTBeamDecoder(network, MakeVocab(), beamWidth: 1, maxSymbolsPerStep: 5)
            .Decode(new float[1, 1], TimeSpan.FromSeconds(1), Graph()).Text;

        await Assert.That(text).IsEqualTo(" a");
        // Two sequences were expanded: the empty one and "a".
        await Assert.That(network.PredictCalls).IsEqualTo(2);
    }
}
