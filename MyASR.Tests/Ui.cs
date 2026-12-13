using Avalonia;
using Avalonia.Headless;

namespace MyASR.Tests;

internal class Ui
{
    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<App>()
        .UseHeadless(new AvaloniaHeadlessPlatformOptions());

    private static readonly Lazy<HeadlessUnitTestSession> Session = new(() => HeadlessUnitTestSession.StartNew(typeof(Ui)));
    public static Task Run(Func<Task> test) =>
        Session.Value.Dispatch(async () => { await test(); return true; }, CancellationToken.None);
}
