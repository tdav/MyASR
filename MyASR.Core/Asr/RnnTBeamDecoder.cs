using System.Diagnostics;
using MyASR.Terms;

namespace MyASR.Asr;

/// <summary>
/// Beam search RNN-T decoder with contextual biasing: modified beam search with a per-frame
/// symbol cap (the same cap as the greedy decoder), scored by the sum of joint log-softmax
/// plus the <see cref="ContextGraph"/> deltas of the hypothesis text.
/// </summary>
/// <remarks>
/// <para>Per encoder frame the beam is expanded in up to <c>maxSymbolsPerStep</c> rounds. In each
/// round every active hypothesis either ends the frame with blank (it joins the next beam) or emits
/// one of its <c>beamWidth</c> best non-blank tokens (it stays active for the next round); the active
/// set is pruned to <c>beamWidth</c>. At the cap the remaining active hypotheses move on without blank,
/// as in the greedy loop. Then the next beam is pruned to <c>beamWidth</c>.</para>
/// <para>Hypotheses are nodes of a token trie, so identical token sequences are the same node: their
/// acoustic scores are merged with log-sum-exp (alignments of one label sequence), their graph state
/// and bonus are identical by construction. The node also caches the prediction-network output, so a
/// prefix runs the LSTM once however many alignments reach it.</para>
/// <para>The graph sees the text that <see cref="Vocabulary.Decode"/> would produce (<c>▁</c> as a
/// space, blank and unk without text); a hypothesis' final score includes <see cref="ContextGraph.Finish"/>.</para>
/// </remarks>
public sealed class RnnTBeamDecoder : IBiasedRnnTDecoder
{
    private readonly IRnnTNetwork network;
    private readonly Vocabulary vocab;
    private readonly int beamWidth;
    private readonly int maxSymbolsPerStep;
    private readonly string[] pieces;

    public RnnTBeamDecoder(IRnnTNetwork network, Vocabulary vocab, int beamWidth = 4, int maxSymbolsPerStep = 10)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(beamWidth, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(maxSymbolsPerStep, 1);
        this.network = network;
        this.vocab = vocab;
        this.beamWidth = beamWidth;
        this.maxSymbolsPerStep = maxSymbolsPerStep;
        pieces = new string[vocab.Count];
        for (var id = 0; id < vocab.Count; id++) pieces[id] = vocab.Decode([id]);
    }

    public AsrResult Decode(float[,] logMelFeatures, TimeSpan audioDuration, ContextGraph graph)
    {
        ArgumentNullException.ThrowIfNull(graph);
        var sw = Stopwatch.StartNew();
        var frameCount = network.EncoderFrames(logMelFeatures, out var frames);

        return DecodeFrames(frames,frameCount,audioDuration,graph,sw);
    }

    internal AsrResult DecodeContext(float[,] mel, TimeSpan duration, ContextGraph graph,
        RnnTGreedyDecoder greedy, IContextRescorer scorer)
    {
        var clock = Stopwatch.StartNew();
        var count = network.EncoderFrames(mel, out var frames);
        var original = greedy.DecodeFrames(frames,count);
        if (string.IsNullOrWhiteSpace(original)) return new AsrResult(original,duration,clock.Elapsed);
        var active = ContextualSpelling.InDomain(original);
        var candidates = DecodeFrames(frames,count,duration,active ? graph : Empty,clock);
        var result = scorer.Select(candidates,original);
        return result with { RecognitionTime=clock.Elapsed, GreedyText=original };
    }

    private static readonly ContextGraph Empty = ContextGraph.Build([],new HashSet<char>(),0);

    private AsrResult DecodeFrames(float[][] frames, int frameCount, TimeSpan audioDuration, ContextGraph graph, Stopwatch sw)
    {
        var root = new Node(null, network.BlankIndex, graph.Root, 0f, '\0');
        var beam = new List<Hypothesis> { new(root, 0f) };
        // Children of the live nodes, keyed by (parent, token): extending a node with the same token
        // in a later frame must reach the same node for merging and for the prediction cache.
        var children = new Dictionary<(Node, int), Node>();
        var topTokens = new int[beamWidth];

        for (var t = 0; t < frameCount; t++)
        {
            var frame = frames[t];
            var ended = new Dictionary<Node, float>();
            var active = beam;
            for (var step = 0; step < maxSymbolsPerStep && active.Count > 0; step++)
            {
                var emitted = new Dictionary<Node, float>();
                foreach (var (node, acoustic) in active)
                {
                    var logits = network.Joint(frame, PredictionOf(node));
                    var logZ = LogSumExp(logits);
                    Merge(ended, node, acoustic + logits[network.BlankIndex] - logZ);

                    var count = TopNonBlank(logits, topTokens);
                    for (var i = 0; i < count; i++)
                    {
                        var token = topTokens[i];
                        var child = ChildOf(node, token, graph, children);
                        Merge(emitted, child, acoustic + logits[token] - logZ);
                    }
                }
                active = Prune(emitted);
                DropHopeless(active, ended);
            }
            // At the symbol cap the hypotheses still emitting move to the next frame, as in greedy.
            foreach (var (node, acoustic) in active) Merge(ended, node, acoustic);

            beam = Prune(ended);
            // Register the whole path of every survivor: with "a" and "axc" in the beam but "ax"
            // pruned, re-extending "a" by x then c must reach the same "ax" and "axc" nodes.
            children.Clear();
            foreach (var (node, _) in beam)
                for (var n = node; n.Parent is { } parent && children.TryAdd((parent, n.Token), n); n = parent) { }
        }

        var candidates = beam.Select(h => new Candidate(vocab.Decode(h.Node.Tokens()), h.Acoustic,
                h.Node.Bonus + graph.Finish(h.Node.GraphState)))
            .OrderByDescending(h => h.Score)
            .DistinctBy(h => h.Text)
            .ToArray();
        return new AsrResult(candidates[0].Text, audioDuration, sw.Elapsed) { Candidates = candidates };
    }

    private float[] PredictionOf(Node node)
    {
        if (node.Prediction is { } cached) return cached;
        // As in the greedy loop, blank on the initial state starts the sequence; every token is
        // then fed on the state left by the previous one.
        var (pred, next) = node.Parent is { } parent
            ? network.Predict(node.Token, parent.State!)
            : network.Predict(network.BlankIndex, network.InitialState());
        node.Prediction = pred;
        node.State = next;
        return pred;
    }

    private Node ChildOf(Node parent, int token, ContextGraph graph, Dictionary<(Node, int), Node> children)
    {
        if (children.TryGetValue((parent, token), out var existing)) return existing;
        // The parent was just joined, so its prediction state is known.
        var state = parent.GraphState;
        var bonus = parent.Bonus;
        var last = parent.LastChar;
        foreach (var c in pieces[token])
        {
            var (next, delta) = graph.Advance(state, c, atWordStart: last is '\0' or ' ');
            state = next;
            bonus += delta;
            last = c;
        }
        var child = new Node(parent, token, state, bonus, last);
        children[(parent, token)] = child;
        return child;
    }

    private static void Merge(Dictionary<Node, float> set, Node node, float acoustic) =>
        set[node] = set.TryGetValue(node, out var existing) ? LogAddExp(existing, acoustic) : acoustic;

    private List<Hypothesis> Prune(Dictionary<Node, float> set)
    {
        var list = new List<Hypothesis>(set.Count);
        foreach (var (node, acoustic) in set) list.Add(new Hypothesis(node, acoustic));
        // Stable: equal scores keep insertion order, which makes the search deterministic.
        var sorted = list.OrderByDescending(h => h.Score).Take(beamWidth).ToList();
        return sorted;
    }

    /// <summary>
    /// Once <paramref name="ended"/> holds a full beam, a still-emitting hypothesis scoring below its
    /// worst member cannot get into this frame's beam (more symbols only add log-probabilities ≤ 0),
    /// so it is not expanded further. A later term bonus is not foreseen: a heuristic, as in
    /// standard RNN-T beam pruning.
    /// </summary>
    private void DropHopeless(List<Hypothesis> active, Dictionary<Node, float> ended)
    {
        if (active.Count == 0 || ended.Count < beamWidth) return;
        var threshold = ended.Select(e => e.Value + e.Key.Bonus).OrderDescending().ElementAt(beamWidth - 1);
        active.RemoveAll(h => h.Score <= threshold);
    }

    private int TopNonBlank(float[] logits, int[] top)
    {
        var count = 0;
        for (var id = 0; id < logits.Length; id++)
        {
            if (id == network.BlankIndex) continue;
            var value = logits[id];
            if (count == top.Length && value <= logits[top[count - 1]]) continue;
            var pos = count < top.Length ? count++ : count - 1;
            while (pos > 0 && logits[top[pos - 1]] < value)
            {
                top[pos] = top[pos - 1];
                pos--;
            }
            top[pos] = id;
        }
        return count;
    }

    private static float LogSumExp(float[] v)
    {
        var max = float.NegativeInfinity;
        foreach (var x in v) if (x > max) max = x;
        var sum = 0.0;
        foreach (var x in v) sum += Math.Exp(x - max);
        return max + (float)Math.Log(sum);
    }

    private static float LogAddExp(float a, float b)
    {
        var max = Math.Max(a, b);
        return max + MathF.Log(MathF.Exp(a - max) + MathF.Exp(b - max));
    }

    /// <summary>Not disposed here: the network is shared with, and disposed by, the greedy decoder.</summary>
    public void Dispose() { }

    private readonly record struct Hypothesis(Node Node, float Acoustic)
    {
        public float Score => Acoustic + Node.Bonus;
    }

    /// <summary>A token sequence: the path from the root. Graph fields describe its text.</summary>
    private sealed class Node(Node? parent, int token, int graphState, float bonus, char lastChar)
    {
        public Node? Parent { get; } = parent;
        public int Token { get; } = token;
        public int GraphState { get; } = graphState;
        /// <summary>Sum of graph deltas over the text so far (refundable part included).</summary>
        public float Bonus { get; } = bonus;
        /// <summary>Last character of the text, '\0' for none.</summary>
        public char LastChar { get; } = lastChar;
        /// <summary>Prediction-network output for this sequence, computed on first use.</summary>
        public float[]? Prediction { get; set; }
        /// <summary>Prediction-network state after this sequence (after the leading blank at the root).</summary>
        public RnnTState? State { get; set; }

        public List<int> Tokens()
        {
            var tokens = new List<int>();
            for (var n = this; n.Parent is not null; n = n.Parent) tokens.Add(n.Token);
            tokens.Reverse();
            return tokens;
        }
    }
}
