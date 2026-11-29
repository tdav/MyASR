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

    /// <summary>Net bonus of a whole hypothesis: the deltas plus the refund at its end.</summary>
    private static float Net(ContextGraph graph, string text)
    {
        var (state, total) = Feed(graph, text);
        return total + graph.Finish(state);
    }

    [Test]
    public async Task Advance_FullTerm_KeepsBonus()
    {
        var graph = ContextGraph.Build(["MT103"], ModelChars, Boost);

        var (state, total) = Feed(graph, "mt103");

        await Assert.That(total).IsEqualTo(5 * Boost).Within(1e-6f);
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
    public async Task Finish_CompletedTermAtEnd_KeepsBonus()
    {
        var graph = ContextGraph.Build(["MT103", "MT202", "MT202COV"], ModelChars, Boost);

        var (mtState, mtTotal) = Feed(graph, "mt103");
        var (shortState, shortTotal) = Feed(graph, "mt202");

        await Assert.That(mtTotal).IsEqualTo(5 * Boost).Within(1e-6f);
        await Assert.That(graph.Finish(mtState)).IsEqualTo(0f);
        await Assert.That(shortTotal).IsEqualTo(5 * Boost).Within(1e-6f);
        await Assert.That(graph.Finish(shortState)).IsEqualTo(0f);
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
    public async Task Advance_TermInsideLongerWord_Refunded()
    {
        var graph = ContextGraph.Build(["MT103", "газ"], ModelChars, Boost);

        var (mtState, mtTotal) = Feed(graph, "mt1030");

        await Assert.That(mtTotal).IsEqualTo(0f).Within(1e-6f);
        await Assert.That(mtState).IsEqualTo(graph.Root);
        await Assert.That(Net(graph, "газета")).IsEqualTo(0f).Within(1e-6f);
    }

    [Test]
    public async Task Advance_TermFollowedBySpace_Locked()
    {
        var graph = ContextGraph.Build(["MT103"], ModelChars, Boost);

        var (afterTerm, _) = Feed(graph, "mt103");
        var (afterSpace, spaceDelta) = graph.Advance(afterTerm, ' ', atWordStart: false);

        await Assert.That(spaceDelta).IsEqualTo(0f);
        await Assert.That(afterSpace).IsEqualTo(graph.Root);
        await Assert.That(Net(graph, "mt103 и")).IsEqualTo(5 * Boost).Within(1e-6f);
    }

    [Test]
    [Arguments("mt103,", 5)]
    [Arguments("mt103, и", 5)]
    [Arguments("mt103.", 5)]
    [Arguments("mt103. и", 5)]
    [Arguments("mt103/", 5)]
    [Arguments("mt103.x", 0)]
    [Arguments("mt103/2", 0)]
    [Arguments("c#", 0)]
    [Arguments("c++", 0)]
    [Arguments("c, c", 2)]
    public async Task Advance_TermFollowedByPunctuation_Locked(string text, int keptChars)
    {
        var graph = ContextGraph.Build(["MT103", "C"], new HashSet<char>([.. ModelChars, ',', '/', '#', '+']), Boost);

        await Assert.That(Net(graph, text)).IsEqualTo(keptChars * Boost).Within(1e-6f);
    }

    [Test]
    [Arguments("node.js", 7)]
    [Arguments("node. и", 4)]
    [Arguments("node.", 4)]
    [Arguments("node.x", 0)]
    [Arguments("node", 4)]
    public async Task Advance_DotInsideTerm_ConfirmsShorterTermOnlyBeforeNonLetter(string text, int keptChars)
    {
        var graph = ContextGraph.Build(["Node", "Node.js"], ModelChars, Boost);

        await Assert.That(Net(graph, text)).IsEqualTo(keptChars * Boost).Within(1e-6f);
    }

    [Test]
    [Arguments("mt..x", 2)]
    [Arguments("mt..", 3)]
    [Arguments("mt.x", 0)]
    public async Task Advance_TermEndingInDotAfterShorterTerm_KeepsConfirmedShorterTerm(string text, int keptChars)
    {
        // «mt» is confirmed by «.» + non-letter; «mt.» only when the char after its own dot is not a letter.
        var graph = ContextGraph.Build(["mt", "mt."], ModelChars, Boost);

        await Assert.That(Net(graph, text)).IsEqualTo(keptChars * Boost).Within(1e-6f);
    }

    [Test]
    public async Task Advance_BrokenMatch_RestartsAtWordStart()
    {
        var graph = ContextGraph.Build(["MT103"], ModelChars, Boost);

        // "mt " breaks on the space, then "mt103" starts afresh after it.
        await Assert.That(Net(graph, "mt mt103")).IsEqualTo(5 * Boost).Within(1e-6f);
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
        await Assert.That(graph.Finish(afterLong)).IsEqualTo(0f);
    }

    [Test]
    public async Task Advance_PrefixTermThenLongerTermThenLetter_Refunds()
    {
        // «mt202» is followed by «c», not a boundary, so it is not confirmed: «mt202co» + «x» earns nothing.
        var graph = ContextGraph.Build(["MT202", "MT202COV"], ModelChars, Boost);

        var (state, total) = Feed(graph, "mt202co");
        var (afterBreak, breakDelta) = graph.Advance(state, 'x', atWordStart: false);

        await Assert.That(total).IsEqualTo(7 * Boost).Within(1e-6f);
        await Assert.That(graph.Finish(state)).IsEqualTo(-7 * Boost).Within(1e-6f);
        await Assert.That(breakDelta).IsEqualTo(-7 * Boost).Within(1e-6f);
        await Assert.That(afterBreak).IsEqualTo(graph.Root);
        await Assert.That(Net(graph, "mt202covx")).IsEqualTo(0f).Within(1e-6f);
    }

    [Test]
    public async Task Advance_PrefixTermConfirmedBySpaceInsideLongerTerm_KeepsShortTermBonus()
    {
        var graph = ContextGraph.Build(["MT103", "MT103 COV"], ModelChars, Boost);

        await Assert.That(Net(graph, "mt103 cx")).IsEqualTo(5 * Boost).Within(1e-6f);
        await Assert.That(Net(graph, "mt103 c")).IsEqualTo(5 * Boost).Within(1e-6f);
        await Assert.That(Net(graph, "mt103 cov")).IsEqualTo(9 * Boost).Within(1e-6f);
    }

    [Test]
    public async Task Advance_MultiWordTerm_MatchesAcrossSpace()
    {
        var graph = ContextGraph.Build(["SWIFT gpi"], ModelChars, Boost);

        var (state, total) = Feed(graph, "swift gpi");

        await Assert.That(total).IsEqualTo(9 * Boost).Within(1e-6f);
        await Assert.That(graph.Finish(state)).IsEqualTo(0f);
    }

    [Test]
    public async Task Advance_MismatchAtWordStart_RefundsAndRestartsInOneStep()
    {
        var graph = ContextGraph.Build(["SWIFT gpi", "MT103"], ModelChars, Boost);

        var (afterSpace, _) = Feed(graph, "swift ");
        var (_, restartDelta) = graph.Advance(afterSpace, 'm', atWordStart: true);

        await Assert.That(restartDelta).IsEqualTo(Boost - 6 * Boost).Within(1e-6f);
        await Assert.That(Net(graph, "swift mt103")).IsEqualTo(5 * Boost).Within(1e-6f);
    }

    [Test]
    [Arguments("mt1030")]
    [Arguments("mt10")]
    [Arguments("mt10x mt1 mt10")]
    [Arguments("xmt103")]
    [Arguments("mt202cox")]
    [Arguments("mt202co")]
    [Arguments("газета газон")]
    [Arguments("mt103.x mt1030 mt10")]
    public async Task Advance_NoConfirmedTerm_NetIsZeroWithoutFloatResidue(string text)
    {
        var graph = ContextGraph.Build(["MT103", "MT202", "MT202COV", "газ"], ModelChars, 0.1f);

        await Assert.That(Math.Abs(Net(graph, text))).IsLessThan(1e-5f);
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

        await Assert.That(Net(graph, "ЕЛКА")).IsEqualTo(4 * Boost).Within(1e-6f);
        await Assert.That(Net(graph, "ёлка")).IsEqualTo(4 * Boost).Within(1e-6f);
        await Assert.That(Net(graph, "Mt103")).IsEqualTo(5 * Boost).Within(1e-6f);
    }
}
