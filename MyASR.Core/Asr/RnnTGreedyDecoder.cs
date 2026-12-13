using System.Diagnostics;

namespace MyASR.Asr;

/// <summary>
/// Greedy RNN-T decoder over an <see cref="IRnnTNetwork"/>: for each encoder frame
/// emits tokens while the joint argmax is not blank (at most maxSymbolsPerStep per frame).
/// </summary>
public sealed class RnnTGreedyDecoder(IRnnTNetwork network, Vocabulary vocab, int maxSymbolsPerStep) : IRnnTDecoder
{
    public AsrResult Decode(float[,] mel, TimeSpan audioDuration)
    {
        var sw = Stopwatch.StartNew();
        var frameCount = network.EncoderFrames(mel, out var frames);
        var text = DecodeFrames(frames, frameCount);
        return new AsrResult(text, audioDuration, sw.Elapsed);
    }

    internal string DecodeFrames(float[][] frames, int frameCount)
    {
        var tokens = new List<int>(64);
        var state = network.InitialState();
        var lastToken = network.BlankIndex;

        for (var t = 0; t < frameCount; t++)
        {
            var emittedAtT = 0;
            while (emittedAtT < maxSymbolsPerStep)
            {
                var (pred, next) = network.Predict(lastToken, state);
                var logits = network.Joint(frames[t], pred);
                var token = ArgMax(logits);
                if (token == network.BlankIndex) break;
                tokens.Add(token);
                lastToken = token;
                state = next;
                emittedAtT++;
            }
        }

        return vocab.Decode(tokens);
    }

    private static int ArgMax(ReadOnlySpan<float> v)
    {
        var idx = 0; var best = v[0];
        for (var i = 1; i < v.Length; i++) if (v[i] > best) { best = v[i]; idx = i; }
        return idx;
    }

    public void Dispose() => network.Dispose();
}
