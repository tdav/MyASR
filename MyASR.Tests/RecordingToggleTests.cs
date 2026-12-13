using System.Reflection;
using Avalonia.Controls;
using Avalonia.Interactivity;
using MyASR.Asr;
using MyASR.Models;
using MyASR.Tests.Asr;

namespace MyASR.Tests;

public class RecordingToggleTests
{
    // Stage the ready state without starting model migration, autostart or user settings writes.
    private static Main CreateReadyWindow(AsrService service, FakeMic mic)
    {
        var window = new Main(service, mic, null!, null!, null!, null!);
        var devices = window.FindControl<ComboBox>("DeviceCombo")!;
        devices.ItemsSource = mic.EnumerateDevices();
        devices.SelectedIndex = 0;
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        typeof(Main).GetField("modelReady", flags)!.SetValue(window, true);
        typeof(Main).GetField("preparing", flags)!.SetValue(window, false);
        window.FindControl<Button>("RecordButton")!.IsEnabled = true;
        return window;
    }

    [Test]
    public Task RecordButtonAndHotkey_ShareToggle() => Ui.Run(async () =>
    {
        var mic = new FakeMic();
        using var service = new AsrService(mic, _ => new FakeEngine(), ModelCatalog.Default);
        var states = new List<AsrState>();
        service.StateChanged += change => states.Add(change.State);
        var window = CreateReadyWindow(service, mic);
        var record = window.FindControl<Button>("RecordButton")!;
        record.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        window.ToggleRecording();
        window.ToggleRecording();
        record.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await Assert.That(states.ToArray()).IsEquivalentTo([
            AsrState.Recording, AsrState.Idle, AsrState.Recording, AsrState.Idle
        ], CollectionOrdering.Matching);
    });
}
