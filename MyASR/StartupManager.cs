using Microsoft.Win32;

namespace MyASR;

/// <summary>Manages the Windows autostart registry entry for MyASR.</summary>
internal static class StartupManager
{
    private static string AgentPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        "Library", "LaunchAgents", "local.MyASR.plist");
    private const string RegistryKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "MyASR";

    /// <summary>Returns <c>true</c> if the app is registered to run at Windows startup.</summary>
    public static bool IsEnabled()
    {
        if (!OperatingSystem.IsWindows()) return File.Exists(AgentPath);
        using var key = Registry.CurrentUser.OpenSubKey(RegistryKey, writable: false);
        return key?.GetValue(ValueName) is string path
            && path.Equals(ExecutablePath(), StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Adds or removes the autostart registry entry.</summary>
    public static void SetEnabled(bool enable)
    {
        if (!OperatingSystem.IsWindows())
        {
            if (!enable) { File.Delete(AgentPath); return; }
            Directory.CreateDirectory(Path.GetDirectoryName(AgentPath)!);
            var path = System.Security.SecurityElement.Escape(Environment.ProcessPath);
            File.WriteAllText(AgentPath, $"""
                <?xml version="1.0" encoding="UTF-8"?>
                <plist version="1.0"><dict><key>Label</key><string>local.MyASR</string>
                <key>ProgramArguments</key><array><string>{path}</string></array>
                <key>RunAtLoad</key><true/></dict></plist>
                """);
            return;
        }
        using var key = Registry.CurrentUser.OpenSubKey(RegistryKey, writable: true)
            ?? throw new InvalidOperationException("Cannot open Run registry key.");

        if (enable)
            key.SetValue(ValueName, ExecutablePath());
        else
            key.DeleteValue(ValueName, throwOnMissingValue: false);
    }

    private static string ExecutablePath() =>
        $"\"{Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "MyASR.exe")}\"";
}
