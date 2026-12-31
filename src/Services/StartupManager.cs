using Microsoft.Win32;

namespace UnityTimeTracker.Services;

public static class StartupManager
{
    private const string RunKeyPath = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run";
    private const string AppName = "TickRate";
    private const string LegacyAppName = "UnityTimeTracker";

    public static bool IsStartWithWindowsEnabled()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, false);
            var value = key?.GetValue(AppName) as string;
            return !string.IsNullOrWhiteSpace(value);
        }
        catch
        {
            return false;
        }
    }

    public static bool SetStartWithWindows(bool enable)
    {
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(RunKeyPath, true);
            if (key == null) return false;

            if (enable)
            {
                if (key.GetValue(LegacyAppName) != null)
                {
                    key.DeleteValue(LegacyAppName, false);
                }

                string? exePath = Environment.ProcessPath;
                if (string.IsNullOrWhiteSpace(exePath))
                {
                    exePath = Application.ExecutablePath;
                }

                if (!string.IsNullOrWhiteSpace(exePath))
                {
                    key.SetValue(AppName, $"\"{exePath}\"", RegistryValueKind.String);
                    return true;
                }
            }
            else
            {
                if (key.GetValue(AppName) != null)
                {
                    key.DeleteValue(AppName, false);
                }
                if (key.GetValue(LegacyAppName) != null)
                {
                    key.DeleteValue(LegacyAppName, false);
                }
                return true;
            }
        }
        catch
        {
            return false;
        }
        return false;
    }
}
