using Microsoft.Extensions.Logging;
using MyASR.Asr;
using MyASR.Asr.Whisper;
using MyASR.Models;

namespace MyASR.Terms;

/// <summary>Shared by desktop recording and WAV evaluation. The dictionary is reloaded between calls.</summary>
public sealed class RecognitionPipeline(Func<TermDictionary?> dictionary, Func<bool> contextual,
    string contextFolder, string? languageModel = null, int width = TermBiasing.ContextWidth, float boost = TermBiasing.ContextBoost,
    bool forceBeam = false, ILogger? logger = null) : IDisposable
{
    private readonly Lazy<ContextRescorer> scorer = new(() => new(contextFolder, languageModel, logger));
    private TermDictionary? last;
    private TermReplacer? exact;
    private ContextualSpelling? spelling;

    public IAsrEngine Create(ModelPaths paths)
    {
        if (paths.Model.Kind == AsrEngineKind.Whisper) return WhisperOnnxEngine.Create(paths);
        var engine = GigaAmRnnTEngine.Create(paths, dictionary, boost, width, logger, forceBeam);
        engine.Context = () => contextual() && dictionary() is not null ? scorer.Value : null;
        return engine;
    }

    public string Apply(string text)
    {
        try
        {
            var terms = dictionary();
            if (terms == null) return text;
            if (!ReferenceEquals(last, terms))
            {
                exact = new TermReplacer(terms);
                spelling = new ContextualSpelling(terms);
                last = terms;
            }
            return contextual() ? spelling!.Apply(text) : exact!.Apply(text);
        }
        catch (Exception ex)
        {
            logger?.LogWarning(ex, "Term correction unavailable");
            return text;
        }
    }

    public void Dispose() { if (scorer.IsValueCreated) scorer.Value.Dispose(); }
}
