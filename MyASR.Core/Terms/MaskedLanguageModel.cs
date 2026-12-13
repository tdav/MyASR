using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;

namespace MyASR.Terms;

/// <summary>WordPiece, local masked-token pseudo-log-likelihood. Only score words already heard by ASR.</summary>
internal sealed class MaskedLanguageModel : IDisposable
{
    private readonly Dictionary<string, int> vocabulary = new(StringComparer.Ordinal);
    private readonly InferenceSession model;
    public MaskedLanguageModel(string folder)
    {
        var entries = File.ReadAllLines(Path.Combine(folder, "vocab.txt"));
        for (int i = 0; i < entries.Length; i++) vocabulary[entries[i]] = i;
        using var options = new SessionOptions { IntraOpNumThreads = 2, InterOpNumThreads = 1 };
        model = new InferenceSession(Path.Combine(folder, "model.onnx"), options);
    }

    internal static List<int> Encode(string word, IReadOnlyDictionary<string, int> vocab)
    {
        var result = new List<int>();
        if (word.Length > 100) return [vocab["[UNK]"]];
        for (int i = 0; i < word.Length;)
        {
            var end = word.Length;
            while (end > i)
            {
                if (vocab.TryGetValue((i == 0 ? "" : "##") + word[i..end], out var piece))
                {
                    result.Add(piece);
                    break;
                }
                end--;
            }
            if (end == i) return [vocab["[UNK]"]];
            i = end;
        }
        return result;
    }

    internal double Score(string[] words, int index)
    {
        var ids = new List<int> { vocabulary["[CLS]"] };
        int start = 0, count = 0;
        for (int i = Math.Max(0, index - 8); i < Math.Min(words.Length, index + 9); i++)
        {
            var pieces = Encode(words[i], vocabulary);
            if (i == index) { start = ids.Count; count = pieces.Count; }
            ids.AddRange(pieces);
        }
        ids.Add(vocabulary["[SEP]"]);
        if (count is 0 or > 6 || ids.Count > 128 || ids[start] == vocabulary["[UNK]"]) return -10;
        var batch = new DenseTensor<long>([count, ids.Count]);
        var positions = new DenseTensor<long>([count]);
        for (int i = 0; i < count; i++)
        {
            for (int j = 0; j < ids.Count; j++) batch[i, j] = ids[j];
            positions[i] = start + i;
            batch[i, start + i] = vocabulary["[MASK]"];
        }
        using var output = model.Run([NamedOnnxValue.CreateFromTensor("ids",batch),
            NamedOnnxValue.CreateFromTensor("positions",positions)]);
        var logits = output.First().AsTensor<float>();
        double sum = 0;
        for (var i = 0; i < count; i++)
        {
            double z = 0;
            for (var j = 0; j < logits.Dimensions[1]; j++) z += Math.Exp(logits[i, j]);
            sum += logits[i, ids[start + i]] - Math.Log(z);
        }
        return sum / count;
    }

    public void Dispose() => model.Dispose();
}
