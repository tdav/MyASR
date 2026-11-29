using MyASR.Asr;

namespace MyASR.Tests.Asr;

public class RnnTGreedyLoopTests
{
    // ids: 0 "a", 1 "b", 2 "c", 3 blank
    private const int Blank = 3;

    private static Vocabulary MakeVocab()
    {
        var path = Path.Combine(Path.GetTempPath(), $"vocab-{Guid.NewGuid():N}.txt");
        File.WriteAllLines(path, ["▁a 0", "b 1", "c 2", "<blk> 3"]);
        try { return Vocabulary.Load(path); }
        finally { File.Delete(path); }
    }

    private static float[] Peak(int id)
    {
        var logits = new float[4];
        logits[id] = 5f;
        return logits;
    }

    [Test]
    public async Task Greedy_EmitsArgmaxUntilBlank()
    {
        // frame 0: blank-start -> a -> b -> blank; frame 1: after b -> c -> blank.
        var network = new FakeRnnTNetwork(Blank, 2, (frame, last) => (frame, last) switch
        {
            (0, Blank) => Peak(0),
            (0, 0) => Peak(1),
            (1, 1) => Peak(2),
            _ => Peak(Blank)
        });
        var decoder = new RnnTGreedyDecoder(network, MakeVocab(), maxSymbolsPerStep: 5);

        var result = decoder.Decode(new float[1, 1], TimeSpan.FromSeconds(1));

        await Assert.That(result.Text).IsEqualTo(" abc");
    }

    [Test]
    public async Task Greedy_CapsSymbolsPerFrame()
    {
        var network = new FakeRnnTNetwork(Blank, 2, (_, _) => Peak(1));
        var decoder = new RnnTGreedyDecoder(network, MakeVocab(), maxSymbolsPerStep: 2);

        var result = decoder.Decode(new float[1, 1], TimeSpan.FromSeconds(1));

        await Assert.That(result.Text).IsEqualTo("bbbb");
        await Assert.That(network.PredictCalls).IsEqualTo(4);
    }
}
