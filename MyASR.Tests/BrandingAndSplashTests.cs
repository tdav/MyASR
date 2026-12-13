using Avalonia.Controls;
using Avalonia.Platform;

namespace MyASR.Tests;

public class BrandingAndSplashTests
{
    [Test]
    public Task ShippedIcon_ContainsSmallAndHighResolutionFrames() => Ui.Run(async () =>
    {
        using var data = new BinaryReader(AssetLoader.Open(new Uri("avares://MyASR/icon.ico")));
        data.ReadUInt32();
        var frames = new int[data.ReadUInt16()];
        for (var i=0; i<frames.Length; i++)
        {
            var size=data.ReadByte();
            frames[i]=size==0 ? 256 : size;
            data.ReadBytes(15);
        }
        await Assert.That(frames).IsEquivalentTo([16, 24, 32, 48, 64, 128, 256]);
    });

    [Test]
    public Task Splash_ShowsCompletedStagesAndIndeterminateModelLoading() => Ui.Run(async () =>
    {
        var splash = new SplashForm();
        try
        {
            var bar = splash.FindControl<ProgressBar>("StageProgress")!;
            var counter = splash.FindControl<TextBlock>("StageCount")!;
            var label = splash.FindControl<TextBlock>("StageLabel")!;
            var stage = splash.ShowStageAsync(3, "Загрузка модели", indeterminate: true);
            await stage;
            var during = (bar.IsIndeterminate, bar.Value, counter.Text, status: label.Text);
            var finalStage = splash.ShowStageAsync(4, "Настройка клавиш");
            await finalStage;
            var beforeCompletion = (bar.IsIndeterminate, bar.Value);
            splash.ReportReady();
            var completed = (bar.IsIndeterminate, bar.Value, counter.Text);

            await Assert.That(during).IsEqualTo((true, 2d, "Этап 3 из 4", "Загрузка модели"));
            await Assert.That(beforeCompletion).IsEqualTo((false, 3d));
            await Assert.That(completed).IsEqualTo((false, 4d, "Готово"));
        }
        finally
        {
            splash.Close();
        }
    });
}
