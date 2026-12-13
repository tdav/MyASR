namespace MyASR.Asr;

public sealed record Candidate(string Text, float Acoustic, float TermBonus)
{
    public float Score => Acoustic + TermBonus;
}

public sealed record AsrResult(string Text, TimeSpan AudioDuration, TimeSpan RecognitionTime)
{
    public string? GreedyText { get; init; }
    public IReadOnlyList<Candidate> Candidates { get; init; } = [];
}
