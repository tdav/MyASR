namespace MyASR.Terms;

/// <summary>App defaults for biasing the final RNN-T decode towards dictionary terms.</summary>
public static class TermBiasing
{
    /// <summary>Context-graph bonus per matched character (log-probability units).</summary>
    public const float DefaultBoostPerChar = 1.5f;

    /// <summary>Hypotheses kept by the beam decoder.</summary>
    public const int DefaultBeamWidth = 4;
}
