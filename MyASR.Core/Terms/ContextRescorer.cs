using System.Text.RegularExpressions;
using MyASR.Asr;
using Microsoft.Extensions.Logging;

namespace MyASR.Terms;

public interface IContextRescorer
{
    AsrResult Select(AsrResult beam, string greedy);
}

public sealed class ContextRescorer : IContextRescorer, IDisposable
{
    private readonly UsageIndex? usage;
    private readonly MaskedLanguageModel? language;
    private readonly ILogger? logger;
    private static readonly Regex Words = new(@"[\p{L}\p{Nd}]+");
    private static string[] Tokens(string text) => Words.Matches(TermMatcher.Normalize(text)).Select(m => m.Value).ToArray();
    private static IEnumerable<string> Protected(string text) => ContextualSpelling.Sensitive.Matches(text).Select(m => m.Value.ToLowerInvariant());

    public ContextRescorer(string folder, string? languageModel = null, ILogger? logger = null)
    {
        this.logger = logger;
        var path = Path.Combine(folder, "usage.sqlite");
        if (File.Exists(path))
            try { usage = new UsageIndex(path); }
            catch (Exception ex) { logger?.LogWarning(ex, "Dictionary index unavailable"); }
        if (languageModel is "rubert-tiny" or "rubert-tiny2")
            try { language = new MaskedLanguageModel(Path.Combine(folder, languageModel)); }
            catch (Exception ex) { logger?.LogWarning(ex, "Language model unavailable"); }
    }

    public AsrResult Select(AsrResult beam, string greedy)
    {
        try
        {
            return beam with { Text = Choose(beam, greedy) };
        }
        catch (Exception ex)
        {
            logger?.LogWarning(ex, "Failed to rank candidates");
            return beam with { Text = greedy };
        }
    }

    private string Choose(AsrResult beam, string greedy)
    {
        if (beam.Candidates.Count == 0 || string.IsNullOrWhiteSpace(greedy)) return greedy;
        var important = Protected(greedy).ToArray();
        var valid = beam.Candidates.Where(c => Protected(c.Text).SequenceEqual(important)).ToArray();
        if (valid.Length == 0) return greedy;
        var best = valid[0];
        var words = Tokens(best.Text);
        var chosen = best.Text;
        double margin = 0.20;
        foreach (var alt in valid.Skip(1))
        {
            if (best.Score - alt.Score > 1.7f) break;
            var other = Tokens(alt.Text);
            if (other.Length != words.Length) continue;
            var changes = Enumerable.Range(0, words.Length).Where(i => words[i] != other[i]).Take(2).ToArray();
            if (changes.Length != 1) continue;
            var pos = changes[0];
            double delta = alt.Score - best.Score;
            if (usage != null) delta += usage.Score(other, pos) - usage.Score(words, pos);
            if (language != null)
                delta += Math.Clamp(0.10 * (language.Score(other, pos) - language.Score(words, pos)), -0.8, 0.8);
            if (delta > margin) { chosen = alt.Text; margin = delta; }
        }
        return chosen;
    }
    public void Dispose() { usage?.Dispose(); language?.Dispose(); }
}
