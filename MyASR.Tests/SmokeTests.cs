using MyASR.Asr;

namespace MyASR.Tests;

public class SmokeTests
{
    [Test]
    public async Task RecognitionRunsWithoutDesktopDependencies()
    {
        var core = typeof(AsrService).Assembly;
        await Assert.That(core.GetName().Name).IsEqualTo("MyASR.Core");
        foreach (var dependency in core.GetReferencedAssemblies())
        {
            await Assert.That(dependency.Name!.StartsWith("Avalonia", StringComparison.Ordinal)).IsFalse();
            await Assert.That(dependency.Name).IsNotEqualTo("PresentationFramework");
        }
    }
}
