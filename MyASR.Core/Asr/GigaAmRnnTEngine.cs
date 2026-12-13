using Microsoft.Extensions.Logging;
using MyASR.Features;
using MyASR.Models;
using MyASR.Terms;

namespace MyASR.Asr;

/// <summary>
/// Preview always uses greedy decoding. A supported model with a nonempty dictionary
/// uses beam search when contextual ranking or explicit term biasing is enabled.
/// </summary>
public sealed class GigaAmRnnTEngine : IPassAwareEngine
{
    public Func<IContextRescorer?>? Context { get; set; }
    private readonly IFeatureExtractor features;
    private readonly IRnnTDecoder greedy;
    private readonly IBiasedRnnTDecoder? beam;
    private readonly bool supportsTermBiasing;
    private readonly Func<TermDictionary?>? terms;
    private readonly IReadOnlySet<char> modelChars;
    private readonly float boostPerChar;
    private readonly bool biasingEnabled;
    private readonly ILogger? logger;
    // Immutable pair swapped as a whole, so a reader never sees a graph of another dictionary.
    private volatile BuiltGraph? graphCache;

    public GigaAmRnnTEngine(IFeatureExtractor features, IRnnTDecoder decoder)
        : this(features, decoder, null, false, null, new HashSet<char>(), 0f)
    {
    }

    internal GigaAmRnnTEngine(
        IFeatureExtractor features,
        IRnnTDecoder greedy,
        IBiasedRnnTDecoder? beam,
        bool supportsTermBiasing,
        Func<TermDictionary?>? terms,
        IReadOnlySet<char> modelChars,
        float boostPerChar,
        ILogger? logger = null,
        bool biasingEnabled = TermBiasing.EnabledByDefault)
    {
        this.biasingEnabled = biasingEnabled;
        this.features = features;
        this.greedy = greedy;
        this.beam = beam;
        this.supportsTermBiasing = supportsTermBiasing;
        this.terms = terms;
        this.modelChars = modelChars;
        this.boostPerChar = boostPerChar;
        this.logger = logger;
    }

    /// <param name="terms">
    /// The dictionary to bias the final text towards, read on every final decode; null (or a null
    /// result) turns biasing off. The context graph is rebuilt only when another instance is returned.
    /// </param>
    public static GigaAmRnnTEngine Create(
        ModelPaths paths,
        Func<TermDictionary?>? terms = null,
        float boostPerChar = TermBiasing.DefaultBoostPerChar,
        int beamWidth = TermBiasing.DefaultBeamWidth,
        ILogger? logger = null,
        bool biasingEnabled = TermBiasing.EnabledByDefault)
    {
        var vocab = Vocabulary.Load(paths.File(GigaAmFiles.Vocab));
        var network = new OnnxRnnTNetwork(
            paths.File(GigaAmFiles.Encoder),
            paths.File(GigaAmFiles.Decoder),
            paths.File(GigaAmFiles.Joint),
            vocab.BlankIndex);
        var greedy = new RnnTGreedyDecoder(network, vocab, paths.Model.MaxSymbolsPerStep);
        var supports = paths.Model.SupportsTermBiasing;
        var beam = supports ? new RnnTBeamDecoder(network, vocab, beamWidth, paths.Model.MaxSymbolsPerStep) : null;
        return new GigaAmRnnTEngine(new MelSpectrogramExtractor(), greedy, beam, supports, terms,
            vocab.Characters(), boostPerChar, logger, biasingEnabled);
    }

    public AsrResult Transcribe(ReadOnlySpan<float> pcm16kMono, TimeSpan audioDuration) =>
        Transcribe(pcm16kMono, audioDuration, DecodePass.Final);

    public AsrResult Transcribe(ReadOnlySpan<float> pcm16kMono, TimeSpan audioDuration, DecodePass pass)
    {
        var mel = features.Extract(pcm16kMono);
        if (pass == DecodePass.Final && supportsTermBiasing && beam is not null)
        {
            var context = Context?.Invoke();
            if ((biasingEnabled || context != null) && CurrentGraph() is { IsEmpty:false } graph)
            {
                if (context != null && beam is RnnTBeamDecoder search && greedy is RnnTGreedyDecoder first)
                    return search.DecodeContext(mel,audioDuration,graph,first,context);
                return beam.Decode(mel,audioDuration,graph);
            }
        }
        return greedy.Decode(mel, audioDuration);
    }

    private ContextGraph? CurrentGraph()
    {
        if (terms is null) return null;
        TermDictionary? dictionary;
        try { dictionary = terms(); }
        catch (Exception ex)
        {
            logger?.LogWarning(ex, "Term dictionary is unavailable; decoding without term biasing");
            return null;
        }
        if (dictionary is null) return null;

        var cache = graphCache;
        if (cache is not null && ReferenceEquals(cache.Source, dictionary)) return cache.Graph;

        var skipped = new List<string>();
        var graph = ContextGraph.Build(dictionary.Entries.Select(e => e.Canonical), modelChars, boostPerChar, skipped);
        if (skipped.Count > 0)
            logger?.LogInformation(
                "Terms with characters the model cannot output are left to exact replacement only: {Terms}",
                string.Join(", ", skipped));
        graphCache = new BuiltGraph(dictionary, graph);
        return graph;
    }

    public void Dispose()
    {
        beam?.Dispose();
        greedy.Dispose();
        (features as IDisposable)?.Dispose();
    }

    private sealed record BuiltGraph(TermDictionary Source, ContextGraph Graph);
}
