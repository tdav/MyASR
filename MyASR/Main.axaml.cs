using Avalonia.Input.Platform;
using System.ComponentModel;
using System.Diagnostics;
using Avalonia.Controls;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Microsoft.Extensions.Logging;
using MyASR.Asr;
using MyASR.Audio;
using MyASR.Hotkeys;
using MyASR.Models;
using MyASR.Terms;

namespace MyASR;

public partial class Main : Window
{
    private const int HotkeyId = 0xA001;
    private const int WM_HOTKEY = 0x0312;
    private const uint MOD_ALT = 1, MOD_CONTROL = 2, MOD_SHIFT = 4, MOD_WIN = 8;

    private readonly IAsrService asr;
    private readonly IMicCapture mic;
    private readonly IModelProvider modelProvider;
    private readonly Func<ModelDescriptor, ModelPaths> pathsFor;
    private readonly Func<ModelDescriptor, DownloadForm> downloadFormFor;
    private readonly IHotkeyManager hotkeys;
    private readonly ILogger<Main>? logger;
    private readonly UserSettings settings;
    private readonly TermDictionaryStore? terms;
    private readonly DispatcherTimer meterTimer = new() { Interval = TimeSpan.FromMilliseconds(32) };
    private readonly Stopwatch clock = new();
    private readonly uint _hotkeyMod, _hotkeyVk;
    private ModelDescriptor selectedModel;
    private bool modelReady, preparing = true, closeRequested, closed;
    private bool hotkeyRegistered;
    private int? anchorBottom;
    private double chromeHeight;
    private PixelPoint? ownPosition;
    private bool suppressSelection;
    private Task? stopping;
    private readonly TranscriptViewModel transcript = new();
    private readonly Action<string>? writeClipboard;
    private bool authorizing;

    public Main(IAsrService asr, IMicCapture mic, IModelProvider modelProvider,
        Func<ModelDescriptor, ModelPaths> pathsFor, Func<ModelDescriptor, DownloadForm> downloadFormFor,
        IHotkeyManager hotkeys, ILogger<Main>? logger = null, Action<string>? writeClipboard = null,
        UserSettings? settings = null, TermDictionaryStore? terms = null)
    {
        InitializeComponent();
        this.settings = settings ?? UserSettings.Load();
        this.terms = terms;
        this.asr = asr;
        this.mic = mic;
        this.modelProvider = modelProvider;
        this.pathsFor = pathsFor;
        this.downloadFormFor = downloadFormFor;
        this.hotkeys = hotkeys;
        this.logger = logger;
        this.writeClipboard = writeClipboard;
        DataContext = transcript;
        selectedModel = ModelCatalog.ById(this.settings.ModelId);
        (_hotkeyMod, _hotkeyVk) = ParseHotkey(this.settings.Hotkey);
        if (_hotkeyVk == 0)
        {
            this.settings.Hotkey = "Ctrl+Shift+X";
            (_hotkeyMod, _hotkeyVk) = ParseHotkey(this.settings.Hotkey);
        }

        Opened += (_, _) =>
        {
            // Окно встаёт у часов: правый нижний угол рабочей области, отступ 12.
            if (Screens.Primary is { } screen)
            {
                var frame = PixelSize.FromSize(FrameSize ?? ClientSize, DesktopScaling);
                var gap = (int)(12 * DesktopScaling);
                Position = new PixelPoint(screen.WorkingArea.Right - frame.Width - gap, screen.WorkingArea.Bottom - frame.Height - gap);
                chromeHeight = (FrameSize ?? ClientSize).Height - ClientSize.Height;
                anchorBottom = screen.WorkingArea.Bottom - gap;
            }
            if (OperatingSystem.IsWindows()) Win32Properties.AddWndProcHookCallback(this, WindowMessage);
            if (hotkeys is MacHotkeys mac) mac.Pressed += ToggleRecording;
            hotkeyRegistered = this.settings.GlobalHotkey && hotkeys.Register(TryGetPlatformHandle()?.Handle ?? 0,
                HotkeyId, _hotkeyMod | 0x4000, _hotkeyVk);
            HotkeyHint.Text = hotkeyRegistered ? this.settings.Hotkey : "";
            UpdateControls();
        };
        // При раскрытии и сжатии нижний край окна остаётся на месте: окно растёт вверх.
        // Высота считается от новой клиентской области: FrameSize и разница размеров в событии запаздывают.
        SizeChanged += (_, e) =>
        {
            if (anchorBottom is not { } bottom || (Screens.ScreenFromWindow(this) ?? Screens.Primary) is not { } screen) return;
            var y = bottom - (int)Math.Round((e.NewSize.Height + chromeHeight) * DesktopScaling);
            var target = Position.WithY(Math.Max(y, screen.WorkingArea.Y));
            ownPosition = target;
            Position = target;
        };
        // Пользователь перетащил окно — запоминаем новый нижний край. Собственный сдвиг при раскрытии
        // и сворачивание окна якорь не меняют.
        PositionChanged += (_, e) =>
        {
            if (anchorBottom is not null && e.Point != ownPosition && WindowState != WindowState.Minimized)
                anchorBottom = e.Point.Y + (int)Math.Round((ClientSize.Height + chromeHeight) * DesktopScaling);
        };
        Closing += OnClosing;
        Closed += (_, _) => Cleanup();
        asr.StateChanged += OnRecognitionStateChanged;
        asr.PreviewReady += PreviewReady;
        asr.ResultReady += ResultReady;
        asr.Failed += RecognitionFailed;
        meterTimer.Tick += (_, _) => UpdateMeter();
        ModelCombo.SelectionChanged += async (_, _) => await SwitchSelectionAsync();
        RecordButton.Click += (_, _) => ToggleRecording();
        ClearButton.Click += (_, _) => { transcript.Clear(); UpdateControls(); };
        Details.IsVisible = this.settings.Expanded;
        ExpandGlyph.RenderTransform = new RotateTransform(this.settings.Expanded ? 180 : 0);
        CloseButton.Click += (_, _) => Close();
        // Шапки нет — окно двигают, потянув за свободное место.
        PointerPressed += (_, e) =>
        {
            if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) BeginMoveDrag(e);
        };
        ExpandButton.Click += (_, _) =>
        {
            this.settings.Expanded = Details.IsVisible = !Details.IsVisible;
            ExpandGlyph.RenderTransform = new RotateTransform(Details.IsVisible ? 180 : 0);
        };
        CopyButton.Click += (_, _) => CopyText(transcript.Text);
        ThemeCheck.IsChecked = this.settings.DarkTheme;
        ThemeCheck.Click += (_, _) =>
        {
            this.settings.DarkTheme = ThemeCheck.IsChecked == true;
            Application.Current!.RequestedThemeVariant = this.settings.DarkTheme
                ? Avalonia.Styling.ThemeVariant.Dark : Avalonia.Styling.ThemeVariant.Light;
        };
        StartupCheck.IsChecked = StartupManager.IsEnabled();
        StartupCheck.Click += (_, _) =>
        {
            try { StartupManager.SetEnabled(StartupCheck.IsChecked == true); }
            catch (Exception ex) { StartupCheck.IsChecked = StartupManager.IsEnabled(); ShowError("Ошибка автозапуска", ex); }
        };
        var pack = ModelRoot.ContextFolder();
        var indexPresent = File.Exists(Path.Combine(pack, "usage.sqlite"));
        var bertPresent = this.settings.LanguageModel is "rubert-tiny" or "rubert-tiny2" &&
            File.Exists(Path.Combine(pack, this.settings.LanguageModel, "model.onnx"));
        PackStatus.Text = (indexPresent ? "Словоформы и примеры доступны." : "Доступен встроенный словарь терминов.") +
            (bertPresent ? " RuBERT доступен для GigaAM v4." : "");
        ContextCheck.IsChecked = this.settings.ContextEnabled;
        ContextCheck.Click += (_, _) => this.settings.ContextEnabled = ContextCheck.IsChecked == true;
        SaveButton.Click += (_, _) => SaveText();
        // Set before subscribing; Click fires only on a user toggle, so loading does not save.
        TermsCheck.IsChecked = this.settings.TermsEnabled;
        TermsCheck.Click += (_, _) => ToggleTerms();
        OpenTermsButton.Click += (_, _) => OpenTerms();
    }

    internal async Task<bool> PrepareAsync(SplashForm splash, CancellationToken cancellation)
    {
        try
        {
            await splash.ShowStageAsync(1, "Поиск микрофонов…");
            var devices = await Task.Run(mic.EnumerateDevices, cancellation);
            cancellation.ThrowIfCancellationRequested();
            DeviceCombo.ItemsSource = devices;
            DeviceCombo.SelectedItem = devices.FirstOrDefault(d => d.Id == settings.MicDeviceId) ?? devices.FirstOrDefault();
            ModelCombo.ItemsSource = ModelCatalog.All;
            ModelCombo.SelectedItem = selectedModel;

            await splash.ShowStageAsync(2, "Проверка файлов модели…");
            await Task.Run(() => LegacyModelLayout.Migrate(ModelRoot.Resolve(), ModelCatalog.GigaAmV3, logger), cancellation);
            if (!await EnsureModelPresentAsync(selectedModel, splash, cancellation)) return false;

            await splash.ShowStageAsync(3, $"Загрузка «{selectedModel.DisplayName}» в память…", indeterminate: true);
            cancellation.ThrowIfCancellationRequested();
            await LoadModelAsync(selectedModel);
            cancellation.ThrowIfCancellationRequested();
            modelReady = true;

            await splash.ShowStageAsync(4, "Настройка горячих клавиш и автозапуска…");
            cancellation.ThrowIfCancellationRequested();
            return true;
        }
        finally
        {
            preparing = false;
            UpdateControls();
        }
    }

    private async Task<bool> EnsureModelPresentAsync(ModelDescriptor descriptor, Window owner, CancellationToken cancellation = default)
    {
        var available = await Task.Run(() => modelProvider.AreModelsAvailable(pathsFor(descriptor)), cancellation);
        cancellation.ThrowIfCancellationRequested();
        if (available) return true;
        StatusLabel.Text = $"Загрузка файлов модели «{descriptor.DisplayName}»…";
        var dialog = downloadFormFor(descriptor);
        return await dialog.ShowDialog<bool>(owner);
    }

    private async Task LoadModelAsync(ModelDescriptor model)
    {
        StatusLabel.Text = $"Загрузка модели «{model.DisplayName}» в память…";
        if (asr.CurrentModel.Id == model.Id) await asr.WarmupAsync();
        else await asr.SwitchModelAsync(model, CancellationToken.None);
    }

    private async Task SwitchSelectionAsync()
    {
        if (suppressSelection || preparing || ModelCombo.SelectedItem is not ModelDescriptor chosen || chosen == selectedModel) return;
        if (!ModelSelectionPolicy.CanSwitch(asr.State))
        {
            RestoreSelection();
            return;
        }

        preparing = true;
        UpdateControls();
        try
        {
            if (!await EnsureModelPresentAsync(chosen, this)) return;
            try
            {
                await LoadModelAsync(chosen);
            }
            catch (Exception ex)
            {
                ShowError("Не удалось сменить модель", ex);
                modelReady = false;
                await LoadModelAsync(selectedModel);
                modelReady = true;
                return;
            }

            selectedModel = chosen;
            modelReady = true;
            settings.ModelId = chosen.Id;
            settings.Save();
        }
        catch (Exception ex) { ShowError("Ошибка подготовки модели", ex); }
        finally
        {
            RestoreSelection();
            preparing = false;
            UpdateControls();
            if (closeRequested) Close();
        }
    }

    private void RestoreSelection()
    {
        suppressSelection = true;
        ModelCombo.SelectedItem = selectedModel;
        suppressSelection = false;
    }

    private void UpdateControls()
    {
        bool idle = asr.State == AsrState.Idle;
        bool recording = asr.State == AsrState.Recording;
        ModelCombo.IsEnabled = !preparing && idle;
        DeviceCombo.IsEnabled = ModelCombo.IsEnabled;
        RecordButton.IsEnabled = !preparing && modelReady && DeviceCombo.SelectedItem != null && (idle || recording);
        RecordLabel.Text = recording ? "Остановить запись" : "Начать запись";
        AutomationProperties.SetName(RecordButton, RecordLabel.Text);
        RecordGlyph.Data = Geometry.Parse(recording ? "M2 2H18V18H2Z" :
            "M10 1 A3 3 0 0 0 7 4 V10 A3 3 0 0 0 13 10 V4 A3 3 0 0 0 10 1 M3 9H5V10A5 5 0 0 0 15 10V9H17V10A7 7 0 0 1 11 17V20H9V17A7 7 0 0 1 3 10Z");
        ContextCheck.IsEnabled = TermsCheck.IsChecked == true && idle && !preparing;
        TermsCheck.IsEnabled = idle && !preparing;
        StatusLabel.Text = preparing ? "Подготовка модели…" : asr.State switch
        {
            AsrState.Recording => "Текст появляется по мере речи и может уточняться.",
            AsrState.Decoding => "Уточняем итоговую расшифровку…",
            _ when !modelReady => ModelSelectionPolicy.NoModelLoadedStatusText(),
            _ when DeviceCombo.SelectedItem == null => "Подключите микрофон и перезапустите приложение.",
            _ when settings.GlobalHotkey && !hotkeyRegistered => $"Сочетание {settings.Hotkey} занято. Для записи используйте кнопку.",
            // В покое строка пульта показывает последнюю фразу, пока она есть.
            _ when transcript.LastLine.Length > 0 => transcript.LastLine,
            _ => selectedModel.LicenceNote ?? "Последняя распознанная фраза автоматически копируется в буфер обмена."
        };
    }

    private IntPtr WindowMessage(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (message == WM_HOTKEY && wParam.ToInt32() == HotkeyId)
        {
            ToggleRecording();
            handled = true;
        }
        return IntPtr.Zero;
    }

    internal async void ToggleRecording()
    {
        if (authorizing || preparing || closeRequested || stopping is not null) return;
        if (asr.State == AsrState.Recording)
        {
            StopRecording();
            return;
        }
        if (asr.State != AsrState.Idle || !modelReady || DeviceCombo.SelectedItem is not DeviceInfo device) return;
        try
        {
            if (mic is MacMicCapture mac)
            {
                authorizing = true;
                try
                {
                    if (!await mac.RequestAccess()) throw new UnauthorizedAccessException(
                        "Разрешите доступ в настройках macOS → Конфиденциальность и безопасность → Микрофон.");
                }
                finally { authorizing = false; }
                if (closed || closeRequested || preparing || !modelReady) return;
            }
            asr.StartCapture(device.Id);
            clock.Restart();
            meterTimer.Start();
        }
        catch (Exception ex) { ShowError("Не удалось открыть микрофон", ex); }
    }

    private void UpdateMeter()
    {
        var db = Math.Clamp(mic.CurrentRmsDb, -60, 0);
        LevelMeter.Value = db + 60;
        LevelLabel.Text = $"{db:F0} дБ";
        ClockLabel.Text = $"{(int)clock.Elapsed.TotalMinutes:00}:{clock.Elapsed.Seconds:00}";
    }

    private async void StopRecording()
    {
        if (stopping != null || asr.State != AsrState.Recording) return;
        meterTimer.Stop();
        clock.Stop();
        LevelMeter.Value = 0;
        LevelLabel.Text = "— дБ";
        ClockLabel.Text = "00:00";
        try
        {
            stopping = asr.StopAndRecognizeAsync();
            await stopping;
        }
        catch (Exception ex) { ShowError("Ошибка завершения записи", ex); }
        finally
        {
            stopping = null;
            if (closeRequested) await Dispatcher.UIThread.InvokeAsync(Close, DispatcherPriority.Background);
        }
    }

    // Preview, final text, and state events share one dispatcher queue so session boundaries retain
    // their order even when the service completes on a worker and the next recording starts on the UI.
    private void PostRecognitionEvent(Action action) => Dispatcher.UIThread.InvokeAsync(() =>
    {
        if (!closed) action();
    });

    private void OnRecognitionStateChanged(AsrStateChanged change) => PostRecognitionEvent(() =>
    {
        if (change.State == AsrState.Recording) transcript.Start();
        if (change.State == AsrState.Idle) transcript.Finish();
        UpdateControls();
    });

    private void PreviewReady(string text) => PostRecognitionEvent(() =>
    {
        transcript.Preview(text);
        ResultBox.CaretIndex = transcript.Text.Length;
    });

    private void ResultReady(AsrResult result) => PostRecognitionEvent(() =>
    {
        var line = transcript.Finish(result.Text);
        ResultBox.CaretIndex = transcript.Text.Length;
        if (line.Length > 0) CopyText(line);
        UpdateControls();
    });

    private void RecognitionFailed(Exception error) => PostRecognitionEvent(() =>
    {
        transcript.Finish();
        if (!closeRequested) ShowError("Ошибка распознавания", error);
    });

    private async void CopyText(string text)
    {
        try
        {
            if (writeClipboard != null) writeClipboard(text);
            else if (Clipboard != null) await Clipboard.SetTextAsync(text);
        }
        catch (Exception ex) { ShowError("Не удалось скопировать текст", ex); }
    }

    private async void SaveText()
    {
        try
        {
            var text = transcript.Text;
            var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                SuggestedFileName = "MyASR.txt",
                FileTypeChoices = [FilePickerFileTypes.TextPlain]
            });
            if (file is null) return;
            await using var stream = await file.OpenWriteAsync();
            if (stream.CanSeek) stream.SetLength(0);
            await using var writer = new StreamWriter(stream);
            await writer.WriteAsync(text);
        }
        catch (Exception ex) { ShowError("Не удалось сохранить текст", ex); }
    }

    private void ToggleTerms()
    {
        settings.TermsEnabled = TermsCheck.IsChecked == true;
        UpdateControls();
        try { settings.Save(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { ShowError("Не удалось сохранить настройки", ex); }
    }

    private void OpenTerms()
    {
        try
        {
            var path = terms?.EnsureUserFile() ?? TermDictionaryStore.DefaultUserPath;
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true })?.Dispose();
        }
        catch (Exception ex) when (ex is Win32Exception or IOException or InvalidOperationException)
        {
            ShowError("Не удалось открыть словарь терминов", ex);
        }
    }

    private void ShowError(string title, Exception ex)
    {
        logger?.LogError(ex, "{Message}", title);
        if (IsVisible) _ = new ErrorWindow(title, ex.Message).ShowDialog(this);
    }

    private void OnClosing(object? sender, WindowClosingEventArgs e)
    {
        closeRequested = true;
        if (preparing || stopping is not null || asr.State != AsrState.Idle)
        {
            e.Cancel = true;
            if (asr.State == AsrState.Recording) Dispatcher.UIThread.InvokeAsync(StopRecording);
        }
    }

    private void Cleanup()
    {
        closed = true;
        meterTimer.Stop();
        asr.StateChanged -= OnRecognitionStateChanged;
        asr.PreviewReady -= PreviewReady;
        asr.ResultReady -= ResultReady;
        asr.Failed -= RecognitionFailed;
        if (OperatingSystem.IsWindows()) Win32Properties.RemoveWndProcHookCallback(this, WindowMessage);
        hotkeys.Dispose();
        if (DeviceCombo.SelectedItem is DeviceInfo device) settings.MicDeviceId = device.Id;
        settings.ModelId = selectedModel.Id;
        try { settings.Save(); } catch (Exception ex) { logger?.LogWarning(ex, "Settings"); }
    }
    /// <summary>Parses a hotkey string like "Ctrl+Shift+X" into Win32 modifiers and virtual key code.</summary>
    private static (uint modifiers, uint vk) ParseHotkey(string hotkey)
    {
        uint modifiers = 0;
        uint vk = 0;

        foreach (var part in hotkey.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            modifiers |= part.ToUpperInvariant() switch
            {
                "CTRL" or "CONTROL" => MOD_CONTROL,
                "ALT" => MOD_ALT,
                "SHIFT" => MOD_SHIFT,
                "WIN" => MOD_WIN,
                _ => 0u
            };

            if (part.Length == 1 && char.IsLetter(part[0]))
            {
                vk = (uint)char.ToUpperInvariant(part[0]);
                continue;
            }

            vk = part.ToUpperInvariant() switch
            {
                "F1" => 0x70u,
                "F2" => 0x71u,
                "F3" => 0x72u,
                "F4" => 0x73u,
                "F5" => 0x74u,
                "F6" => 0x75u,
                "F7" => 0x76u,
                "F8" => 0x77u,
                "F9" => 0x78u,
                "F10" => 0x79u,
                "F11" => 0x7Au,
                "F12" => 0x7Bu,
                "SPACE" => 0x20u,
                "ENTER" or "RETURN" => 0x0Du,
                "TAB" => 0x09u,
                "ESC" or "ESCAPE" => 0x1Bu,
                "INS" or "INSERT" => 0x2Du,
                "DEL" or "DELETE" => 0x2Eu,
                "HOME" => 0x24u,
                "END" => 0x23u,
                "PGUP" or "PAGEUP" => 0x21u,
                "PGDN" or "PAGEDOWN" => 0x22u,
                "PAUSE" or "BREAK" => 0x13u,
                "SCROLL" or "SCROLLLOCK" => 0x91u,
                _ => vk
            };
        }

        return (modifiers, vk);
    }


}
