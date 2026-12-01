using Microsoft.Win32;

namespace Hedges.Platform.Win32.Shell;

/// <summary>
/// Manages per-user Launch-at-Sign-In via HKCU\Software\Microsoft\Windows\CurrentVersion\Run (FR-121, zero UAC).
/// Automatically skips registry writes in Portable Mode (.portable marker present).
/// </summary>
public static class StartupRegistryService
{
    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "Hedges";

    public static bool IsPortableMode() =>
        File.Exists(Path.Combine(AppContext.BaseDirectory, ".portable"));

    public static bool IsEnabled()
    {
        if (IsPortableMode()) return false;
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: false);
            return key?.GetValue(ValueName) is string s && !string.IsNullOrWhiteSpace(s);
        }
        catch
        {
            return false;
        }
    }

    public static bool SetEnabled(bool enabled)
    {
        if (IsPortableMode()) return false;
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: true);
            if (key is null) return false;

            if (enabled)
            {
                var exePath = Environment.ProcessPath;
                if (string.IsNullOrWhiteSpace(exePath)) return false;
                key.SetValue(ValueName, $"\"{exePath}\"");
            }
            else
            {
                key.DeleteValue(ValueName, throwOnMissingValue: false);
            }
            return true;
        }
        catch
        {
            return false;
        }
    }
}
