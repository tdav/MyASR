using MyASR.Terms;

namespace MyASR.Asr;

public interface IRnnTDecoder : IDisposable
{
    AsrResult Decode(float[,] logMelFeatures, TimeSpan audioDuration);
}

/// <summary>An RNN-T decoder whose search is biased towards the terms of a <see cref="ContextGraph"/>.</summary>
public interface IBiasedRnnTDecoder : IDisposable
{
    AsrResult Decode(float[,] logMelFeatures, TimeSpan audioDuration, ContextGraph graph);
}
