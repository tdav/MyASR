namespace MyASR.Terms;

/// <summary>App defaults for biasing the final RNN-T decode towards dictionary terms.</summary>
public static class TermBiasing
{
    /// <summary>
    /// Whether the app biases the final decode towards dictionary terms. Off until the Task 13 tuning
    /// gates pass; flip to true only then. Exact term replacement does not depend on it.
    /// </summary>
    public const bool EnabledByDefault = false;

    /// <summary>Context-graph bonus per matched character (log-probability units).</summary>
    public const float DefaultBoostPerChar = 1.5f;

    /// <summary>Hypotheses kept by the beam decoder.</summary>
    public const int DefaultBeamWidth = 4;
}
