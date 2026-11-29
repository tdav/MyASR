namespace MyASR.Terms;

/// <summary>
/// Character-level context graph (a trie over normalized dictionary terms) for contextual biasing
/// in RNN-T beam search: a hypothesis gets <c>boostPerChar</c> for every character that extends a
/// term match, and the bonus is refunded unless the match ends as a whole confirmed term.
/// </summary>
/// <remarks>
/// <para>Rules:</para>
/// <list type="bullet">
/// <item>Terms are normalized with <see cref="TermMatcher.Normalize"/> (lower case, ё → е) and
/// trimmed; a term with a character outside <c>modelChars</c> is not added and goes to
/// <c>skipped</c>. Spaces inside multi-word terms are allowed when ' ' is a model character.</item>
/// <item>A term can only start when <c>atWordStart</c> is true (start of text or after a space).</item>
/// <item>Each matched character adds <c>+boostPerChar</c>. All of it stays refundable until a
/// completed term is confirmed.</item>
/// <item>A completed term is confirmed (its bonus locked, never refunded) by a right word boundary,
/// the same rule as <see cref="TermMatcher.IsRightBoundary"/>: the next character is not a letter,
/// digit, '#' or '+'; a '.' or '/' confirms only when the character after it is not a letter or
/// digit (so «MT103.» and «MT103, …» confirm, «C#», «C++», «Node.js», «MT1030», «газета» do not).
/// The end of the hypothesis (<see cref="Finish"/>) is a boundary too. The '.' or '/' itself, when
/// it is not part of a term, earns no bonus.</item>
/// <item>The state stays in a completed node, so a longer term with this prefix (MT202 → MT202COV)
/// can continue; the shorter term is then confirmed only if the character that continues it is a
/// boundary (e.g. «mt103 cov» confirms «mt103» at the space), otherwise its bonus goes with the
/// longer match.</item>
/// <item>On a mismatch everything not confirmed is refunded and the state falls to <see cref="Root"/>;
/// if <c>c</c> is at a word start and starts a term, the match restarts from it in the same step.
/// This is the Aho–Corasick failure link restricted to suffixes that begin at a word start,
/// simplified: a broken match never resumes inside itself (e.g. at a word after a space within a
/// multi-word term).</item>
/// <item>Net bonus of a hypothesis after <see cref="Finish"/> is exactly the bonus of its confirmed
/// terms; refunds are computed as a char count × <c>boostPerChar</c>.</item>
/// </list>
/// <para>States: trie nodes <c>0 .. n-1</c>, plus <c>n + t</c> for "completed term t followed by a
/// '.' or '/' that is not a trie edge, awaiting the next character".</para>
/// <para>Immutable after <see cref="Build"/>, so concurrent reads are safe.</para>
/// </remarks>
public sealed class ContextGraph
{
    // Node n's outgoing edges are edgeChars/edgeTargets[edgeStart[n] .. edgeStart[n + 1]), sorted by char.
    private readonly int[] edgeStart;
    private readonly char[] edgeChars;
    private readonly int[] edgeTargets;
    private readonly int[] depth;
    // Chars on the path to the node that belong to terms confirmed along that path.
    private readonly int[] confirmedChars;
    // For a node reached by '.' or '/' from a completed term: that term's depth; otherwise -1.
    private readonly int[] dotTermDepth;
    private readonly bool[] isTerminal;
    private readonly float boostPerChar;

    private ContextGraph(
        int[] edgeStart, char[] edgeChars, int[] edgeTargets, int[] depth, int[] confirmedChars,
        int[] dotTermDepth, bool[] isTerminal, float boostPerChar)
    {
        this.edgeStart = edgeStart;
        this.edgeChars = edgeChars;
        this.edgeTargets = edgeTargets;
        this.depth = depth;
        this.confirmedChars = confirmedChars;
        this.dotTermDepth = dotTermDepth;
        this.isTerminal = isTerminal;
        this.boostPerChar = boostPerChar;
    }

    /// <summary>The state with no match in progress.</summary>
    public int Root => 0;

    /// <summary>True when no term made it into the graph.</summary>
    public bool IsEmpty => edgeStart[1] == 0;

    private int NodeCount => depth.Length;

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
        var depth = new int[count];
        var confirmedChars = new int[count];
        var dotTermDepth = new int[count];
        dotTermDepth[0] = -1;
        var edge = 0;
        for (var node = 0; node < count; node++)
        {
            edgeStart[node] = edge;
            foreach (var (c, target) in children[node].OrderBy(pair => pair.Key))
            {
                edgeChars[edge] = c;
                edgeTargets[edge] = target;
                edge++;
                // Parents are created before children, so the parent's values are already final.
                depth[target] = depth[node] + 1;
                confirmedChars[target] = Math.Max(
                    confirmedChars[node], ConfirmedBy(terminal[node], depth[node], dotTermDepth[node], c));
                dotTermDepth[target] = terminal[node] && c is '.' or '/' ? depth[node] : -1;
            }
        }
        edgeStart[count] = edge;

        return new ContextGraph(
            edgeStart, edgeChars, edgeTargets, depth, confirmedChars, dotTermDepth, [.. terminal], boostPerChar);
    }

    /// <summary>
    /// Feeds one hypothesis character. <paramref name="atWordStart"/> is true when the previous
    /// character is the start of text or a space. <c>Delta</c> is <c>+boostPerChar</c> for a matched
    /// character minus the unconfirmed bonus refunded when the match breaks.
    /// </summary>
    public (int State, float Delta) Advance(int state, char c, bool atWordStart)
    {
        if ((uint)state >= (uint)(2 * NodeCount))
            throw new ArgumentOutOfRangeException(nameof(state), state, "Not a state of this graph.");

        c = char.ToLowerInvariant(c);
        if (c == 'ё')
            c = 'е';

        int refundChars;
        if (state >= NodeCount)
        {
            // A completed term followed by '.' or '/': a letter or digit now breaks it.
            var term = state - NodeCount;
            refundChars = char.IsLetterOrDigit(c)
                ? depth[term] - Math.Max(confirmedChars[term], dotTermDepth[term])
                : 0;
        }
        else
        {
            int child;
            if (state != Root && (child = FindChild(state, c)) >= 0)
                return (child, boostPerChar);
            if (isTerminal[state] && c is '.' or '/')
                return (NodeCount + state, 0f);
            refundChars = depth[state] - Math.Max(
                confirmedChars[state], ConfirmedBy(isTerminal[state], depth[state], dotTermDepth[state], c));
        }

        var refund = refundChars * boostPerChar;
        int next;
        if (atWordStart && (next = FindChild(Root, c)) >= 0)
            return (next, boostPerChar - refund);
        return (Root, -refund);
    }

    /// <summary>
    /// The refund (zero or negative) at the end of the hypothesis, which counts as a word boundary:
    /// a completed term is kept, an unfinished match is taken back.
    /// </summary>
    public float Finish(int state)
    {
        if ((uint)state >= (uint)(2 * NodeCount))
            throw new ArgumentOutOfRangeException(nameof(state), state, "Not a state of this graph.");
        if (state >= NodeCount || isTerminal[state])
            return 0f;
        var kept = Math.Max(confirmedChars[state], dotTermDepth[state]);
        return -(depth[state] - kept) * boostPerChar;
    }

    // Chars that the char c right after a node confirms (0 when it confirms nothing).
    private static int ConfirmedBy(bool nodeIsTerminal, int nodeDepth, int nodeDotTermDepth, char c)
    {
        if (nodeIsTerminal && LocksTerm(c))
            return nodeDepth;
        if (nodeDotTermDepth >= 0 && !char.IsLetterOrDigit(c))
            return nodeDotTermDepth;
        return 0;
    }

    // A char that directly confirms a completed term before it ('.' and '/' wait for the next char).
    private static bool LocksTerm(char c) => TermMatcher.IsBoundary(c) && c is not ('#' or '+' or '.' or '/');

    private int FindChild(int node, char c)
    {
        var start = edgeStart[node];
        var index = Array.BinarySearch(edgeChars, start, edgeStart[node + 1] - start, c);
        return index >= 0 ? edgeTargets[index] : -1;
    }
}
