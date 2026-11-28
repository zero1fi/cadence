using System;
using Cadence.Core;
using Microsoft.Win32;

namespace Cadence.Settings;

/// <summary>"Start with Windows" via the per-user Run key (no admin rights, no scheduled tasks).</summary>
public static class StartupManager
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "Cadence";
    public const string TrayArgument = "--tray";

    private static string Command => $"\"{Environment.ProcessPath}\" {TrayArgument}";

    public static bool IsEnabled()
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKey, writable: false);
        return key?.GetValue(ValueName) is string;
    }

    public static bool Apply(bool enabled)
    {
        if (SettingsStore.IsIsolated) return true; // never touch the real Run key from an isolated instance
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(RunKey, writable: true);
            if (enabled)
            {
                // Rewrite if the exe moved since it was registered.
                if (key.GetValue(ValueName) as string != Command) key.SetValue(ValueName, Command);
            }
            else if (key.GetValue(ValueName) != null)
            {
                key.DeleteValue(ValueName, throwOnMissingValue: false);
            }
            return true;
        }
        catch (Exception ex)
        {
            ErrorLog.Write("Startup registration failed", ex);
            return false;
        }
    }
}
