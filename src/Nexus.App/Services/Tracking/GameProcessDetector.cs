using System.Diagnostics;
using System.IO;
using Microsoft.Win32;

namespace Nexus.App.Services.Tracking;

/// <summary>Detects running games by process name only (no memory access, no screen capture, no input).</summary>
public static class GameProcessDetector
{
    public static bool IsRunning(GameDefinition def)
    {
        foreach (var name in def.ProcessNames)
        {
            try
            {
                var procs = Process.GetProcessesByName(name);
                bool any = procs.Length > 0;
                foreach (var p in procs) p.Dispose();
                if (any) return true;
            }
            catch { }
        }
        return false;
    }
}

/// <summary>Optional start with Windows (current user, HKCU Run key).</summary>
public static class StartupService
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "NEXUS";

    public static void Apply(bool enabled, bool startHidden = false)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey, writable: true);
            if (key == null) return;
            if (enabled)
            {
                var exe = Environment.ProcessPath;
                if (!string.IsNullOrWhiteSpace(exe))
                    key.SetValue(ValueName, startHidden ? $"\"{exe}\" --hidden" : $"\"{exe}\"");
            }
            else
            {
                key.DeleteValue(ValueName, throwOnMissingValue: false);
            }
        }
        catch { }
    }

    /// <summary>True when the Run entry passes --hidden (start in the tray without a window).</summary>
    public static bool IsStartHidden()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey, writable: false);
            var value = key?.GetValue(ValueName) as string;
            return value != null && value.Contains("--hidden", StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    public static bool IsEnabled()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey, writable: false);
            return key?.GetValue(ValueName) != null;
        }
        catch
        {
            return false;
        }
    }
}
