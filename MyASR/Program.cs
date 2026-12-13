using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using MyASR.Asr;
using MyASR.Asr.Whisper;
using MyASR.Audio;
using MyASR.Hotkeys;
using MyASR.Models;
using MyASR.Terms;
using System.ComponentModel;
using Avalonia.Controls;
using Avalonia;
using Avalonia.Threading;
using System.IO;
using System.Net.Http;

namespace MyASR;

internal static class Program
{
    [STAThread]
    static void Main(string[] args) => AppBuilder.Configure<App>().UsePlatformDetect().StartWithClassicDesktopLifetime(args);
}

public partial class App : Application
{
    public override void Initialize() => Avalonia.Markup.Xaml.AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        base.OnFrameworkInitializationCompleted();
        if (ApplicationLifetime is not Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime app) return;
        var services = new ServiceCollection();
        services.AddLogging(b =>
        {
            b.AddConsole().AddDebug().SetMinimumLevel(LogLevel.Information);
            AddFileLogging(b);
        });

        // One settings instance: the main window edits it, and term post-processing reads it at call time.
        var settings = UserSettings.Load();
        services.AddSingleton(settings);
        services.AddSingleton(_ => new HttpClient { Timeout = TimeSpan.FromMinutes(15) });
        services.AddSingleton<IModelSourceResolver>(_ =>
            new ModelSourceResolver(settings.ModelSources));
        services.AddSingleton<IModelProvider, ModelProvider>();
        services.AddSingleton<Func<ModelDescriptor, ModelPaths>>(_ =>
        {
            var root = ModelRoot.Resolve();
            return descriptor => new ModelPaths(root, descriptor);
        });
        if (OperatingSystem.IsMacOS())
        {
            services.AddSingleton<IMicCapture, MacMicCapture>();
            services.AddSingleton<IHotkeyManager, MacHotkeys>();
        }
        else
        {
            services.AddSingleton<IMicCapture, WasapiMicCapture>();
            services.AddSingleton<IHotkeyManager, WindowsHotkeyManager>();
        }

        services.AddSingleton(sp =>
        {
            var store = sp.GetRequiredService<TermDictionaryStore>();
            return new RecognitionPipeline(() => settings.TermsEnabled ? store.Current : null,
                () => settings.ContextEnabled, ModelRoot.ContextFolder(),
                settings.LanguageModel, logger: sp.GetService<ILogger<RecognitionPipeline>>());
        });

        services.AddSingleton(sp => new TermDictionaryStore(
            TermDictionaryStore.ReadBuiltin, TermDictionaryStore.DefaultUserPath,
            sp.GetService<ILogger<TermDictionaryStore>>()));

        services.AddSingleton<IAsrService>(sp => new AsrService(
            sp.GetRequiredService<IMicCapture>(),
            descriptor => sp.GetRequiredService<RecognitionPipeline>().Create(new ModelPaths(ModelRoot.Resolve(), descriptor)),
            ModelCatalog.ById(settings.ModelId),
            sp.GetRequiredService<RecognitionPipeline>().Apply));

        services.AddSingleton<Func<ModelDescriptor, DownloadForm>>(sp => descriptor => new DownloadForm(
            sp.GetRequiredService<IModelProvider>(),
            sp.GetRequiredService<Func<ModelDescriptor, ModelPaths>>()(descriptor),
            sp.GetService<ILogger<DownloadForm>>()));
        services.AddTransient<Main>();

        var sp = services.BuildServiceProvider();
        app.Exit += (_, _) => sp.Dispose();
        app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        RequestedThemeVariant = settings.DarkTheme ? Avalonia.Styling.ThemeVariant.Dark : Avalonia.Styling.ThemeVariant.Light;
        var splash = new SplashForm();
        var startup = new CancellationTokenSource();
        splash.Closing += CancelStartup;
        splash.Opened += StartMainWindow;
        splash.Show();

        void CancelStartup(object? sender, WindowClosingEventArgs e)
        {
            e.Cancel = true;
            startup.Cancel();
            splash.ReportCancellation();
        }

        async void StartMainWindow(object? sender, EventArgs e)
        {
            splash.Opened -= StartMainWindow;
            try
            {
                startup.Token.ThrowIfCancellationRequested();
                var main = sp.GetRequiredService<Main>();
                if (!await main.PrepareAsync(splash, startup.Token)) return;
                splash.ReportReady();
                await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
                startup.Token.ThrowIfCancellationRequested();
                app.MainWindow = main;
                main.Show();
                app.ShutdownMode = ShutdownMode.OnMainWindowClose;
            }
            catch (OperationCanceledException) when (startup.IsCancellationRequested) { }
            catch (Exception ex)
            {
                if (!startup.IsCancellationRequested)
                {
                    System.Diagnostics.Trace.TraceError("Ошибка запуска MyASR: {0}", ex);
                    await new ErrorWindow("Не удалось подготовить диктовку", ex.Message).ShowDialog(splash);
                }
            }
            finally
            {
                startup.Dispose();
                splash.Closing -= CancelStartup;
                splash.Close();
                if (app.ShutdownMode == ShutdownMode.OnExplicitShutdown) app.Shutdown();
            }
        }
    }

    private static void AddFileLogging(ILoggingBuilder b)
    {
        var logDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "MyASR", "logs");
        Directory.CreateDirectory(logDir);
        var path = Path.Combine(logDir, $"app-{DateTime.Now:yyyyMMdd}-{Environment.ProcessId}.log");
        var writer = new StreamWriter(path, append: true) { AutoFlush = true };
        b.AddProvider(new SimpleFileLoggerProvider(writer));
    }

    private sealed class SimpleFileLoggerProvider(TextWriter w) : ILoggerProvider
    {
        public ILogger CreateLogger(string categoryName) => new SimpleFileLogger(w, categoryName);
        public void Dispose() => w.Dispose();
    }

    private sealed class SimpleFileLogger(TextWriter w, string category) : ILogger
    {
        public IDisposable BeginScope<TState>(TState state) where TState : notnull => NullScope.Instance;
        public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Information;
        public void Log<TState>(LogLevel level, EventId id, TState state, Exception? ex, Func<TState, Exception?, string> formatter)
        {
            if (!IsEnabled(level)) return;
            lock (w) w.WriteLine($"{DateTime.Now:HH:mm:ss.fff} {level} {category} :: {formatter(state, ex)} {ex}");
        }
        private sealed class NullScope : IDisposable { public static readonly NullScope Instance = new(); public void Dispose() { } }
    }
}
