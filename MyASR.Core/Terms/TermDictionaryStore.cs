using System.IO;
using System.Text;
using Microsoft.Extensions.Logging;

namespace MyASR.Terms;

/// <summary>Built-in dictionary merged with the personal file, which is reloaded when its write time changes.</summary>
public sealed class TermDictionaryStore
{
    private const string BuiltinResourceName = "MyASR.terms.builtin.txt";

    private const string Template =
        "# Личный словарь терминов MyASR.\r\n" +
        "# Формат строки: канон | алиас, алиас\r\n" +
        "# Пример: pacs.008 | пакс 008, пакс ноль ноль восемь\r\n" +
        "# Строки с # игнорируются. Запись здесь заменяет встроенную с тем же каноном.\r\n";

    private readonly Func<string> builtinText;
    private readonly string userPath;
    private readonly ILogger? logger;
    private readonly object gate = new();
    private TermDictionary? builtin;
    private TermDictionary current = TermDictionary.Empty;
    private DateTime loadedWriteTimeUtc = DateTime.MinValue;
    private bool loaded;

    public TermDictionaryStore(Func<string> builtinText, string userPath, ILogger? logger = null)
    {
        this.builtinText = builtinText ?? throw new ArgumentNullException(nameof(builtinText));
        this.userPath = userPath ?? throw new ArgumentNullException(nameof(userPath));
        this.logger = logger;
        EnsureTemplate();
    }

    /// <summary>%LocalAppData%\MyASR\terms.txt</summary>
    public static string DefaultUserPath { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MyASR", "terms.txt");

    public TermDictionary Current
    {
        get
        {
            lock (gate)
            {
                Refresh();
                return current;
            }
        }
    }

    /// <summary>Text of the dictionary embedded into the assembly (Assets\terms.builtin.txt).</summary>
    public static string ReadBuiltin()
    {
        using var stream = typeof(TermDictionaryStore).Assembly.GetManifestResourceStream(BuiltinResourceName)
            ?? throw new InvalidOperationException($"Embedded resource {BuiltinResourceName} was not found");
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return reader.ReadToEnd();
    }

    /// <summary>Recreates the personal file from the template if it was deleted, and returns its path.</summary>
    public string EnsureUserFile()
    {
        EnsureTemplate();
        return userPath;
    }

    private void EnsureTemplate()
    {
        try
        {
            if (File.Exists(userPath)) return;
            var folder = Path.GetDirectoryName(userPath);
            if (!string.IsNullOrEmpty(folder)) Directory.CreateDirectory(folder);
            File.WriteAllText(userPath, Template, new UTF8Encoding(true));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger?.LogWarning(ex, "Could not create the personal term dictionary {Path}", userPath);
        }
    }

    private void Refresh()
    {
        DateTime writeTime;
        try
        {
            writeTime = File.Exists(userPath) ? File.GetLastWriteTimeUtc(userPath) : DateTime.MinValue;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger?.LogWarning(ex, "Could not stat the personal term dictionary {Path}", userPath);
            writeTime = loadedWriteTimeUtc;
        }

        if (loaded && writeTime == loadedWriteTimeUtc) return;

        var userDictionary = TermDictionary.Empty;
        if (writeTime != DateTime.MinValue)
        {
            try
            {
                var warnings = new List<string>();
                userDictionary = TermDictionary.Parse(File.ReadAllText(userPath), warnings);
                foreach (var warning in warnings)
                    logger?.LogWarning("{Path}: {Warning}", userPath, warning);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Keep the previous dictionary; the write time is not recorded, so the next access retries.
                logger?.LogWarning(ex, "Could not read the personal term dictionary {Path}; keeping the previous one", userPath);
                builtin ??= TermDictionary.Parse(builtinText());
                if (!loaded) current = builtin; // nothing loaded yet: serve built-in terms, but leave 'loaded' false so the next access retries
                return;
            }
        }

        builtin ??= TermDictionary.Parse(builtinText());
        current = TermDictionary.Merge(builtin, userDictionary);
        loadedWriteTimeUtc = writeTime;
        loaded = true;
    }
}
