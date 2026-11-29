using MyASR.Asr;

namespace MyASR.Tests.Asr;

/// <summary>
/// Scripted network: frame i is a vector whose element 0 is i; the prediction vector and the
/// state carry the last token in element 0, so <c>logitsFor</c> sees (frame, lastToken).
/// </summary>
public sealed class FakeRnnTNetwork(int blankIndex, int frameCount, Func<int, int, float[]> logitsFor) : IRnnTNetwork
{
    public int BlankIndex { get; } = blankIndex;
    public int PredictCalls { get; private set; }

    public int EncoderFrames(float[,] mel, out float[][] frames)
    {
        frames = new float[frameCount][];
        for (var i = 0; i < frameCount; i++) frames[i] = [i];
        return frameCount;
    }

    public RnnTState InitialState() => new([BlankIndex], [0f]);

    public (float[] pred, RnnTState next) Predict(int token, RnnTState state)
    {
        PredictCalls++;
        return ([token], new RnnTState([token], [state.C[0] + 1]));
    }

    public float[] Joint(float[] encFrame, float[] pred) => logitsFor((int)encFrame[0], (int)pred[0]);

    public void Dispose() { }
}
