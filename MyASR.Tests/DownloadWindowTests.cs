using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.Interactivity;
using MyASR.Models;

namespace MyASR.Tests;

public class DownloadWindowTests
{
    private sealed class Provider(Func<IProgress<DownloadProgress>?, CancellationToken, Task> acquire) : IModelProvider
    {
        public bool AreModelsAvailable(ModelPaths paths) => false;
        public Task EnsureDownloadedAsync(ModelPaths paths, IProgress<DownloadProgress>? progress, CancellationToken ct)
            => acquire(progress, ct);
    }

    [Test]
    public Task RetryAfterFailure_ShowsDetailAndReturnsSuccess() => Ui.Run(async () =>
    {
        var owner = new Window();
        owner.Show();
            DownloadForm dialog = null!;
            int attempts = 0;
            bool retryOffered = false;
            var provider = new Provider((_, _) =>
            {
                if (++attempts > 1) return Task.CompletedTask;
                Dispatcher.UIThread.Post(() =>
                {
                    var retry = dialog.FindControl<Button>("RetryButton")!;
                    retryOffered = retry.IsVisible &&
                        (dialog.FindControl<TextBlock>("DetailText")!).Text!.Contains("I/O test");
                    retry.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                });
                return Task.FromException(new IOException("I/O test"));
            });
            dialog = new DownloadForm(provider, new ModelPaths(".", ModelCatalog.Default));
        var result = (success: await dialog.ShowDialog<bool>(owner), retryOffered, attempts);
        owner.Close();
        await Assert.That(result.success).IsTrue();
        await Assert.That(result.retryOffered).IsTrue();
        await Assert.That(result.attempts).IsEqualTo(2);
    });

    [Test]
    public Task ClosingDuringTransfer_ReportsProgressAndWaitsForCancellation() => Ui.Run(async () =>
    {
        var owner = new Window();
        owner.Show();
            DownloadForm dialog = null!;
            double percent = -1;
            bool cleanedUp = false;
            var provider = new Provider(async (progress, token) =>
            {
                progress!.Report(new DownloadProgress("encoder", 50, 100, 2000, 0, 1));
                Dispatcher.UIThread.Post(() =>
                {
                    percent = (dialog.FindControl<ProgressBar>("DownloadBar")!).Value;
                    dialog.Close();
                });
                try { await Task.Delay(Timeout.Infinite, token); }
                finally { cleanedUp = token.IsCancellationRequested; }
            });
            dialog = new DownloadForm(provider, new ModelPaths(".", ModelCatalog.Default));
        var result = (success: await dialog.ShowDialog<bool>(owner), percent, cleanedUp);
        owner.Close();
        await Assert.That(result.success).IsFalse();
        await Assert.That(result.percent).IsEqualTo(50);
        await Assert.That(result.cleanedUp).IsTrue();
    });
}
