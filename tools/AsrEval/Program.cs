using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using MyASR.Asr;
using MyASR.Audio;
using MyASR.Models;
using MyASR.Terms;

var positional = new List<string>();
string? modelId = null, termsPath = null;
bool context = false;
string? language = null, replay = null;
float boost = TermBiasing.ContextBoost;
int beam = TermBiasing.ContextWidth;
// Greedy baseline unless --context, --language, --beam or --boost is supplied.
var biasing = TermBiasing.EnabledByDefault;
try
{
    for (var i = 0; i < args.Length; i++)
    {
        switch (args[i])
        {
            case "--context": context = true; break;
            case "--language": language = args[++i]; context = true; break;
            case "--replay": replay = args[++i]; break;
            case "--model": modelId = args[++i]; break;
            case "--terms": termsPath = args[++i]; break;
            case "--boost": { boost = float.Parse(args[++i], System.Globalization.CultureInfo.InvariantCulture); biasing = true; break; }
            case "--beam": { beam = int.Parse(args[++i], System.Globalization.CultureInfo.InvariantCulture); biasing = true; break; }
            default:
                if (args[i].StartsWith("--", StringComparison.Ordinal)) throw new ArgumentException($"Unknown option {args[i]}");
                positional.Add(args[i]);
                break;
        }
    }
    // Legacy form: the optional third positional argument is the model id.
    if (positional.Count == 3 && modelId is null) modelId = positional[2];
    else if (positional.Count != 2) throw new ArgumentException("Expected <manifest.tsv> <report.json>.");
}
catch (Exception e) when (e is ArgumentException or IndexOutOfRangeException or FormatException)
{
    Console.Error.WriteLine("AsrEval <manifest.tsv> <report.json> [--model <id>] [--terms builtin|<path>|none] [--context] [--language rubert-tiny|rubert-tiny2] [--replay <json>] [--boost <float>] [--beam <int>]");
    Console.Error.WriteLine(e.Message);
    return 2;
}

var manifest = Path.GetFullPath(positional[0]);
var reportPath = positional[1];
var model = modelId is null
    ? ModelCatalog.Default
    : ModelCatalog.All.Single(m => m.Id == modelId);
if (model.Kind != AsrEngineKind.RnnT)
    throw new ArgumentException("Select a GigaAM RNN-T model.");
var builtin = TermDictionary.Parse(TermDictionaryStore.ReadBuiltin());
var dictionary = termsPath switch
{
    "none" => null,
    null or "builtin" => builtin,
    _ => TermDictionary.Parse(File.ReadAllText(termsPath, Encoding.UTF8))
};
var dictionaryTerms = (dictionary ?? builtin).Entries.Select(e => e.Canonical).DistinctBy(TermMatcher.Normalize).ToArray();
using var pipeline = new RecognitionPipeline(() => dictionary, () => context,
    Path.Combine(ModelRoot.Resolve(), "context"), language, beam, boost, biasing);
using var engine = replay == null ? pipeline.Create(new ModelPaths(ModelRoot.Resolve(), model)) : null;
var decoder = dictionary != null && model.SupportsTermBiasing && (biasing || context) ? "beam" : "greedy";
JsonElement? cached = replay == null ? null : JsonDocument.Parse(File.ReadAllText(replay)).RootElement.GetProperty("clips");
using var rescorer = replay != null && context ? new ContextRescorer(Path.Combine(ModelRoot.Resolve(), "context"), language) : null;
using var process = Process.GetCurrentProcess();
long sampledPeak = 0;
var rows = new List<Clip>();
foreach (var line in File.ReadLines(manifest, Encoding.UTF8))
{
    var fields = line.Split('\t');
    if (fields.Length is not (2 or 3)) throw new FormatException($"Invalid manifest row {rows.Count + 1}");
    var path = Path.GetFullPath(fields[0], Path.GetDirectoryName(manifest)!);
    var pcm = WavReader.ReadMono16kFloat(path);
    var duration = TimeSpan.FromSeconds(pcm.Length / 16000d);
    var timer = Stopwatch.StartNew();
    AsrResult result;
    if (cached is { } data)
    {
        var clip = data[rows.Count];
        if (clip.GetProperty("File").GetString() != Path.GetFileName(path)) throw new InvalidDataException("Replay file mismatch");
        var raw = clip.TryGetProperty("Raw", out var rawText) ? rawText.GetString() : clip.GetProperty("Hypothesis").GetString();
        var greedy = clip.TryGetProperty("Greedy", out var original) ? original.GetString() : raw;
        var candidates = clip.TryGetProperty("Candidates", out var c) ? c.Deserialize<Candidate[]>() : null;
        result = new AsrResult(raw!, duration, TimeSpan.Zero) { Candidates = candidates ?? [], GreedyText = greedy };
        if (rescorer != null && result.Candidates.Count > 0) result = rescorer.Select(result, greedy!);
    }
    else result = AsrService.TranscribeRecording(engine!, pcm);
    var hypothesis = pipeline.Apply(result.Text);
    timer.Stop();
    process.Refresh();
    sampledPeak = Math.Max(sampledPeak, process.WorkingSet64);
    // Distinct by normalized form (case, ё = е): a term listed twice must not count twice.
    var expectedTerms = fields.Length == 3
        ? fields[2].Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .DistinctBy(TermMatcher.Normalize).ToArray()
        : [];
    var expectedCounts = Count(expectedTerms);
    var foundCounts = Count(TermMatcher.Find(hypothesis, expectedCounts.Keys));
    var termsFound = expectedCounts.Sum(e => Math.Min(e.Value, foundCounts.GetValueOrDefault(e.Key)));
    var falseTerms = 0;
    if (dictionaryTerms.Length > 0)
    {
        var eligible = expectedTerms.Length > 0 ? expectedTerms.Concat(dictionaryTerms).ToArray() : dictionaryTerms;
        var inReference = Count(TermMatcher.Find(fields[1], eligible));
        falseTerms = Count(TermMatcher.Find(hypothesis, eligible))
            .Sum(h => Math.Max(0, h.Value - inReference.GetValueOrDefault(h.Key)));
    }
    var referenceWords = Words(fields[1]);
    var actualWords = Words(hypothesis);
    if (referenceWords.Length == 0) throw new FormatException($"Empty reference for {path}");
    var referenceChars = string.Concat(referenceWords).ToCharArray();
    var actualChars = string.Concat(actualWords).ToCharArray();
    rows.Add(new(Path.GetFileName(path), fields[1], hypothesis, duration.TotalSeconds,
        timer.Elapsed.TotalSeconds, referenceWords.Length, Distance(referenceWords, actualWords),
        referenceChars.Length, Distance(referenceChars, actualChars),
        expectedTerms.Length, termsFound, falseTerms, result.Candidates, result.Text, result.GreedyText ?? result.Text, Distance(referenceWords, Words(result.Text))));
}

if (rows.Count == 0) throw new FormatException("Empty manifest.");
var seconds = rows.Sum(r => r.RecognitionSeconds);
var nTerms = rows.Sum(r => r.TermsExpected);
var hits = rows.Sum(r => r.TermsFound);
var falseHits = rows.Sum(r => r.FalseTerms);
var summary = new
{
    context,
    language,
    replay,
    fixes = rows.Sum(r => Math.Max(0, r.RawWordErrors - r.WordErrors)),
    regressions = rows.Sum(r => Math.Max(0, r.WordErrors - r.RawWordErrors)),
    p95 = rows.Select(r => r.RecognitionSeconds).Order().ElementAt((int)Math.Ceiling(rows.Count * 0.95) - 1),
    peakMiB = Math.Max(sampledPeak, process.PeakWorkingSet64) / 1048576d,
    rtf = seconds / rows.Sum(r => r.AudioSeconds),
    precision = hits + falseHits == 0 ? (double?)null : (double)hits / (hits + falseHits),
    f1 = nTerms == 0 ? (double?)null : 2d * hits / (nTerms + hits + falseHits),
    model = model.Id,
    count = rows.Count,
    words = rows.Sum(r => r.Words),
    wordErrors = rows.Sum(r => r.WordErrors),
    wer = rows.Sum(r => r.WordErrors) / (double)rows.Sum(r => r.Words),
    cer = rows.Sum(r => r.CharErrors) / (double)rows.Sum(r => r.Chars),
    audioSeconds = rows.Sum(r => r.AudioSeconds),
    recognitionSeconds = rows.Sum(r => r.RecognitionSeconds),
    termsExpected = rows.Sum(r => r.TermsExpected),
    termsFound = rows.Sum(r => r.TermsFound),
    termRecall = rows.Sum(r => r.TermsExpected) == 0 ? (double?)null
        : rows.Sum(r => r.TermsFound) / (double)rows.Sum(r => r.TermsExpected),
    falseTerms = rows.Sum(r => r.FalseTerms),
    terms = termsPath,
    decoder,
    boost = decoder == "beam" ? boost : (float?)null,
    beam = decoder == "beam" ? beam : (int?)null
};
var options = new JsonSerializerOptions
{
    WriteIndented = true,
    Encoder = System.Text.Encodings.Web.JavaScriptEncoder.Create(System.Text.Unicode.UnicodeRanges.All)
};
File.WriteAllText(reportPath, JsonSerializer.Serialize(new { summary, clips = rows }, options));
Console.WriteLine(JsonSerializer.Serialize(summary, options));
return 0;

static Dictionary<string, int> Count(IEnumerable<string> terms)
{
    var counts = new Dictionary<string, int>(StringComparer.Ordinal);
    foreach (var term in terms) counts[term] = counts.GetValueOrDefault(term) + 1;
    return counts;
}

static string[] Words(string text) => Regex.Matches(
    text.Normalize().ToLowerInvariant().Replace('ё', 'е'), @"[\p{L}\p{Nd}]+")
    .Select(m => m.Value).ToArray();

static int Distance<T>(T[] reference, T[] actual) where T : IEquatable<T>
{
    var row = Enumerable.Range(0, actual.Length + 1).ToArray();
    for (var i = 0; i < reference.Length; i++)
    {
        var diagonal = row[0];
        row[0] = i + 1;
        for (var j = 0; j < actual.Length; j++)
        {
            var previous = row[j + 1];
            row[j + 1] = Math.Min(Math.Min(row[j] + 1, previous + 1),
                diagonal + (reference[i].Equals(actual[j]) ? 0 : 1));
            diagonal = previous;
        }
    }
    return row[^1];
}

record Clip(string File, string Reference, string Hypothesis, double AudioSeconds,
    double RecognitionSeconds, int Words, int WordErrors, int Chars, int CharErrors,
    int TermsExpected, int TermsFound, int FalseTerms, IReadOnlyList<Candidate> Candidates, string Raw, string Greedy, int RawWordErrors);
