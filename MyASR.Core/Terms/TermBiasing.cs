namespace MyASR.Terms;

/// <summary>App defaults for biasing the final RNN-T decode towards dictionary terms.</summary>
public static class TermBiasing
{
    // Paired defaults for desktop dictation and evaluation with contextual rescoring.
    public const float ContextBoost = 0.45f;
    public const int ContextWidth = 8;

    /// <summary>Standalone decoding without an explicit context scorer stays greedy.</summary>
    public const bool EnabledByDefault = false;

    /// <summary>Context-graph bonus per matched character (log-probability units).</summary>
    public const float DefaultBoostPerChar = 1.5f;

    /// <summary>Hypotheses kept by the beam decoder.</summary>
    public const int DefaultBeamWidth = 4;
}
