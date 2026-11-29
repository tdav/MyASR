namespace MyASR.Asr;

/// <summary>Why the audio is decoded: a live preview that is redone many times, or the final text.</summary>
public enum DecodePass { Preview, Final }

/// <summary>
/// An engine that can decode the preview more cheaply than the final text.
/// <see cref="IAsrEngine.Transcribe(ReadOnlySpan{float}, TimeSpan)"/> is the <see cref="DecodePass.Final"/> pass.
/// </summary>
public interface IPassAwareEngine : IAsrEngine
{
    AsrResult Transcribe(ReadOnlySpan<float> pcm16kMono, TimeSpan audioDuration, DecodePass pass);
}
