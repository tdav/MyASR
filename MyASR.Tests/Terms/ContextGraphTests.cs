using MyASR.Terms;

namespace MyASR.Tests.Terms;

public class ContextGraphTests
{
    private const float Boost = 0.5f;

    private static readonly HashSet<char> ModelChars =
        [.. "abcdefghijklmnopqrstuvwxyz0123456789абвгдежзийклмнопрстуфхцчшщъыьэюя. "];

    /// <summary>Feeds the text char by char the way the decoder will and sums the deltas.</summary>
    private static (int State, float Total) Feed(ContextGraph graph, string text, int? from = null, char previous = ' ')
    {
        var state = from ?? graph.Root;
        var total = 0f;
        foreach (var c in text)
        {
            var (next, delta) = graph.Advance(state, c, atWordStart: previous == ' ');
            state = next;
            total += delta;
            previous = c;
        }
        return (state, total);
    }

    [Test]
    public async Task Advance_FullTerm_KeepsBonus()
    {
        var graph = ContextGraph.Build(["MT103"], ModelChars, Boost);

        var (state, total) = Feed(graph, "mt103");

        await Assert.That(total).IsEqualTo(5 * Boost).Within(1e-6f);
        await Assert.That(state).IsEqualTo(graph.Root);
        await Assert.That(graph.Finish(state)).IsEqualTo(0f);
    }

    [Test]
    public async Task Advance_EachMatchedCharGivesOneBoost()
    {
        var graph = ContextGraph.Build(["MT103"], ModelChars, Boost);

        var (state, delta) = graph.Advance(graph.Root, 'm', atWordStart: true);
        var (_, delta2) = graph.Advance(state, 't', atWordStart: false);

        await Assert.That(delta).IsEqualTo(Boost).Within(1e-6f);
        await Assert.That(delta2).IsEqualTo(Boost).Within(1e-6f);
    }

    [Test]
    public async Task Advance_BrokenMatch_RefundsBonus()
    {
        var graph = ContextGraph.Build(["MT103"], ModelChars, Boost);

        var (state, total) = Feed(graph, "mt1x");

        await Assert.That(total).IsEqualTo(0f).Within(1e-6f);
        await Assert.That(state).IsEqualTo(graph.Root);
    }

    [Test]
    public async Task Finish_RefundsUnfinishedMatch()
    {
        var graph = ContextGraph.Build(["MT103"], ModelChars, Boost);

        var (state, total) = Feed(graph, "mt1");

        await Assert.That(total).IsEqualTo(3 * Boost).Within(1e-6f);
        await Assert.That(graph.Finish(state)).IsEqualTo(-3 * Boost).Within(1e-6f);
        await Assert.That(graph.Finish(graph.Root)).IsEqualTo(0f);
    }

    [Test]
    public async Task Advance_MidWord_DoesNotStart()
    {
        var graph = ContextGraph.Build(["MT103"], ModelChars, Boost);

        var (state, total) = Feed(graph, "xmt103");

        await Assert.That(total).IsEqualTo(0f);
        await Assert.That(state).IsEqualTo(graph.Root);
    }

    [Test]
    public async Task Advance_BrokenMatch_RestartsAtWordStart()
    {
        var graph = ContextGraph.Build(["MT103"], ModelChars, Boost);

        // "mt " breaks on the space, then "mt103" starts afresh after it.
        var (state, total) = Feed(graph, "mt mt103");

        await Assert.That(total).IsEqualTo(5 * Boost).Within(1e-6f);
        await Assert.That(state).IsEqualTo(graph.Root);
    }

    [Test]
    public async Task Advance_BrokenMatch_DoesNotRestartMidWord()
    {
        // "mmt103": the match "m" breaks on the second "m"; that "m" is mid-word, so nothing restarts.
        var graph = ContextGraph.Build(["MT103"], ModelChars, Boost);

        var (state, total) = Feed(graph, "mmt103");

        await Assert.That(total).IsEqualTo(0f).Within(1e-6f);
        await Assert.That(state).IsEqualTo(graph.Root);
    }

    [Test]
    public async Task Advance_PrefixTermThenLongerTerm()
    {
        var graph = ContextGraph.Build(["MT202", "MT202COV"], ModelChars, Boost);

        var (afterShort, shortTotal) = Feed(graph, "mt202");
        var (afterLong, longTotal) = Feed(graph, "cov", afterShort, previous: '2');

        await Assert.That(shortTotal).IsEqualTo(5 * Boost).Within(1e-6f);
        await Assert.That(afterShort).IsNotEqualTo(graph.Root);
        await Assert.That(graph.Finish(afterShort)).IsEqualTo(0f);
        await Assert.That(longTotal).IsEqualTo(3 * Boost).Within(1e-6f);
        await Assert.That(afterLong).IsEqualTo(graph.Root);
    }

    [Test]
    public async Task Advance_PrefixTermThenBreak_KeepsShortTermBonus()
    {
        var graph = ContextGraph.Build(["MT202", "MT202COV"], ModelChars, Boost);

        var (state, total) = Feed(graph, "mt202co");
        var (_, breakDelta) = graph.Advance(state, 'x', atWordStart: false);

        await Assert.That(total).IsEqualTo(7 * Boost).Within(1e-6f);
        await Assert.That(graph.Finish(state)).IsEqualTo(-2 * Boost).Within(1e-6f);
        await Assert.That(breakDelta).IsEqualTo(-2 * Boost).Within(1e-6f);
    }

    [Test]
    public async Task Advance_MultiWordTerm_MatchesAcrossSpace()
    {
        var graph = ContextGraph.Build(["SWIFT gpi"], ModelChars, Boost);

        var (state, total) = Feed(graph, "swift gpi");

        await Assert.That(total).IsEqualTo(9 * Boost).Within(1e-6f);
        await Assert.That(state).IsEqualTo(graph.Root);
    }

    [Test]
    public async Task Advance_MismatchAtWordStart_RefundsAndRestartsInOneStep()
    {
        var graph = ContextGraph.Build(["SWIFT gpi", "MT103"], ModelChars, Boost);

        var (afterSpace, _) = Feed(graph, "swift ");
        var (_, restartDelta) = graph.Advance(afterSpace, 'm', atWordStart: true);
        var (state, total) = Feed(graph, "swift mt103");

        await Assert.That(restartDelta).IsEqualTo(Boost - 6 * Boost).Within(1e-6f);
        await Assert.That(total).IsEqualTo(5 * Boost).Within(1e-6f);
        await Assert.That(state).IsEqualTo(graph.Root);
    }

    [Test]
    public async Task Build_SkipsTermsWithCharsOutsideModel()
    {
        var skipped = new List<string>();

        var graph = ContextGraph.Build(["C#", "MT103"], ModelChars, Boost, skipped);

        await Assert.That(skipped).IsEquivalentTo(["C#"]);
        await Assert.That(graph.IsEmpty).IsFalse();
        var (_, total) = Feed(graph, "c");
        await Assert.That(total).IsEqualTo(0f);
    }

    [Test]
    public async Task Build_NoUsableTerms_IsEmpty()
    {
        var graph = ContextGraph.Build(["C#", "  "], ModelChars, Boost);

        await Assert.That(graph.IsEmpty).IsTrue();
        await Assert.That(graph.Advance(graph.Root, 'c', atWordStart: true)).IsEqualTo((graph.Root, 0f));
    }

    [Test]
    public async Task Advance_IsCaseInsensitiveAndYoAware()
    {
        var graph = ContextGraph.Build(["Ёлка", "MT103"], ModelChars, Boost);

        var (yoState, yoTotal) = Feed(graph, "ЕЛКА");
        var (eState, eTotal) = Feed(graph, "ёлка");
        var (mtState, mtTotal) = Feed(graph, "Mt103");

        await Assert.That(yoTotal).IsEqualTo(4 * Boost).Within(1e-6f);
        await Assert.That(eTotal).IsEqualTo(4 * Boost).Within(1e-6f);
        await Assert.That(mtTotal).IsEqualTo(5 * Boost).Within(1e-6f);
        await Assert.That(yoState).IsEqualTo(graph.Root);
        await Assert.That(eState).IsEqualTo(graph.Root);
        await Assert.That(mtState).IsEqualTo(graph.Root);
    }
}
