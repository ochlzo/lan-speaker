using Microsoft.Win32;

namespace LanSpeaker.App.Tray;

/// <summary>
/// Manages the per-user Windows Startup registry entry (HKCU Run) without requiring elevation.
/// </summary>
internal static class StartupManager
{
    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "LanSpeaker";

    public static bool IsEnabled()
    {
        try
        {
            string? currentExe = Environment.ProcessPath;
            if (string.IsNullOrWhiteSpace(currentExe) || IsDotNetHost(currentExe))
            {
                return false;
            }

            using RegistryKey? key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: false);
            string? value = key?.GetValue(ValueName) as string;
            if (string.IsNullOrWhiteSpace(value))
            {
                return false;
            }

            string registeredPath = Unquote(value.Trim());
            return string.Equals(registeredPath, currentExe, StringComparison.OrdinalIgnoreCase)
                && File.Exists(registeredPath);
        }
        catch
        {
            return false;
        }
    }

    public static void SetEnabled(bool enabled)
    {
        if (!enabled)
        {
            using RegistryKey? existingKey = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: true);
            existingKey?.DeleteValue(ValueName, throwOnMissingValue: false);
            return;
        }

        string? exePath = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(exePath))
        {
            throw new InvalidOperationException("Could not determine the current application path.");
        }

        if (IsDotNetHost(exePath))
        {
            throw new InvalidOperationException(
                "Start with Windows requires running LanSpeaker.exe directly (not via dotnet.exe).");
        }

        using RegistryKey key = Registry.CurrentUser.CreateSubKey(RunKeyPath, writable: true)
            ?? throw new InvalidOperationException("Could not open or create Windows Startup registry key.");

        key.SetValue(ValueName, $"\"{exePath}\"", RegistryValueKind.String);
    }

    internal static bool IsDotNetHost(string processPath) =>
        string.Equals(Path.GetFileName(processPath), "dotnet.exe", StringComparison.OrdinalIgnoreCase);

    internal static string Unquote(string value) =>
        value.Length >= 2 && value[0] == '"' && value[^1] == '"'
            ? value[1..^1]
            : value;
}
