namespace MyASR.Asr;

/// <summary>Prediction-network state (LSTM h and c), each of length 320. Treated as immutable.</summary>
public sealed record RnnTState(float[] H, float[] C);

/// <summary>
/// The RNN-T network (encoder, prediction network, joint) without any search loop,
/// so greedy and beam decoders can share it and decode loops can run on a fake.
/// </summary>
public interface IRnnTNetwork : IDisposable
{
    int BlankIndex { get; }

    /// <summary>Runs the encoder; returns the number of valid frames and the frames, each of length 768.</summary>
    int EncoderFrames(float[,] mel, out float[][] frames);

    RnnTState InitialState();

    /// <summary>Runs the prediction network for <paramref name="token"/>; returns a new state, never mutates the input.</summary>
    (float[] pred, RnnTState next) Predict(int token, RnnTState state);

    /// <summary>Joint network output: raw logits (not log-softmax) over the vocabulary including blank.</summary>
    float[] Joint(float[] encFrame, float[] pred);
}
