namespace MyASR.Terms;

/// <summary>
/// Character-level context graph (a trie over normalized dictionary terms) for contextual biasing
/// in RNN-T beam search: a hypothesis gets <c>boostPerChar</c> for every character that extends a
/// term match, and the bonus is refunded if the match breaks or never completes.
/// </summary>
/// <remarks>
/// <para>Rules:</para>
/// <list type="bullet">
/// <item>Terms are normalized with <see cref="TermMatcher.Normalize"/> (lower case, ё → е) and
/// trimmed; a term with a character outside <c>modelChars</c> is not added and goes to
/// <c>skipped</c>. Spaces inside multi-word terms are allowed when ' ' is a model character.</item>
/// <item>A term can only start when <c>atWordStart</c> is true (start of text or after a space).</item>
/// <item>Each matched character adds <c>+boostPerChar</c>.</item>
/// <item>Completing a term locks the bonus earned so far: it is never refunded. If the completed node
/// has no children the state returns to <see cref="Root"/>; otherwise the state stays in the node so
/// a longer term with this prefix (MT202 → MT202COV) can continue, and only the bonus earned after
/// the last completed term is refundable.</item>
/// <item>On a mismatch the refundable bonus is taken back and the state falls to <see cref="Root"/>;
/// if <c>c</c> is itself at a word start and starts a term, the match restarts from it. This is the
/// Aho–Corasick failure link restricted to suffixes that begin at a word start, simplified: a broken
/// match never resumes inside itself (e.g. at a word after a space within a multi-word term).</item>
/// <item>Completion is recorded on the term's last character; the graph cannot see whether the next
/// character is a word boundary, so the decoder judges that by the characters it feeds next.</item>
/// </list>
/// <para>Immutable after <see cref="Build"/>, so concurrent reads are safe.</para>
/// </remarks>
public sealed class ContextGraph
{
    // Node n's outgoing edges are edgeChars/edgeTargets[edgeStart[n] .. edgeStart[n + 1]), sorted by char.
    private readonly int[] edgeStart;
    private readonly char[] edgeChars;
    private readonly int[] edgeTargets;
    // Characters matched since the last completed term on the path to the node (the refundable part).
    private readonly int[] pendingChars;
    private readonly bool[] isTerminal;
    private readonly float boostPerChar;

    private ContextGraph(
        int[] edgeStart, char[] edgeChars, int[] edgeTargets, int[] pendingChars, bool[] isTerminal, float boostPerChar)
    {
        this.edgeStart = edgeStart;
        this.edgeChars = edgeChars;
        this.edgeTargets = edgeTargets;
        this.pendingChars = pendingChars;
        this.isTerminal = isTerminal;
        this.boostPerChar = boostPerChar;
    }

    /// <summary>The state with no match in progress.</summary>
    public int Root => 0;

    /// <summary>True when no term made it into the graph.</summary>
    public bool IsEmpty => edgeStart[1] == 0;

    public static ContextGraph Build(
        IEnumerable<string> canonicalTerms,
        IReadOnlySet<char> modelChars,
        float boostPerChar,
        ICollection<string>? skipped = null)
    {
        ArgumentNullException.ThrowIfNull(canonicalTerms);
        ArgumentNullException.ThrowIfNull(modelChars);
        if (!float.IsFinite(boostPerChar) || boostPerChar < 0)
            throw new ArgumentOutOfRangeException(nameof(boostPerChar), boostPerChar, "Must be finite and non-negative.");

        var children = new List<Dictionary<char, int>> { new() };
        var terminal = new List<bool> { false };
        foreach (var term in canonicalTerms)
        {
            var normalized = TermMatcher.Normalize(term).Trim();
            if (normalized.Length == 0)
                continue;
            if (!normalized.All(modelChars.Contains))
            {
                skipped?.Add(term);
                continue;
            }

            var node = 0;
            foreach (var c in normalized)
            {
                if (!children[node].TryGetValue(c, out var next))
                {
                    next = children.Count;
                    children[node][c] = next;
                    children.Add([]);
                    terminal.Add(false);
                }
                node = next;
            }
            terminal[node] = true;
        }

        var count = children.Count;
        var edgeStart = new int[count + 1];
        var edgeChars = new char[count - 1];
        var edgeTargets = new int[count - 1];
        var pendingChars = new int[count];
        var edge = 0;
        for (var node = 0; node < count; node++)
        {
            edgeStart[node] = edge;
            foreach (var (c, target) in children[node].OrderBy(pair => pair.Key))
            {
                edgeChars[edge] = c;
                edgeTargets[edge] = target;
                edge++;
                // Parents are created before children, so the parent's value is already final.
                pendingChars[target] = terminal[node] ? 1 : pendingChars[node] + 1;
            }
        }
        edgeStart[count] = edge;

        return new ContextGraph(edgeStart, edgeChars, edgeTargets, pendingChars, [.. terminal], boostPerChar);
    }

    /// <summary>
    /// Feeds one hypothesis character. <paramref name="atWordStart"/> is true when the previous
    /// character is the start of text or a space. <c>Delta</c> is the bonus for the newly matched
    /// character minus the refundable bonus lost on a mismatch.
    /// </summary>
    public (int State, float Delta) Advance(int state, char c, bool atWordStart)
    {
        if ((uint)state >= (uint)pendingChars.Length)
            throw new ArgumentOutOfRangeException(nameof(state), state, "Not a state of this graph.");

        c = char.ToLowerInvariant(c);
        if (c == 'ё')
            c = 'е';

        int next;
        if (state != Root && (next = FindChild(state, c)) >= 0)
            return (Settle(next), boostPerChar);

        // No continuation (or no match in progress): refund, then start a term only at a word start.
        var refund = PendingBonus(state);
        if (atWordStart && (next = FindChild(Root, c)) >= 0)
            return (Settle(next), boostPerChar - refund);
        return (Root, -refund);
    }

    /// <summary>The refund (zero or negative) for a match left unfinished at the end of the hypothesis.</summary>
    public float Finish(int state)
    {
        if ((uint)state >= (uint)pendingChars.Length)
            throw new ArgumentOutOfRangeException(nameof(state), state, "Not a state of this graph.");
        return -PendingBonus(state);
    }

    private float PendingBonus(int state) => isTerminal[state] ? 0f : pendingChars[state] * boostPerChar;

    // A completed term with no longer continuation goes back to Root.
    private int Settle(int node) => isTerminal[node] && edgeStart[node] == edgeStart[node + 1] ? Root : node;

    private int FindChild(int node, char c)
    {
        var start = edgeStart[node];
        var index = Array.BinarySearch(edgeChars, start, edgeStart[node + 1] - start, c);
        return index >= 0 ? edgeTargets[index] : -1;
    }
}
