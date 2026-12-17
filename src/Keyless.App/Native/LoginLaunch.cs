using Microsoft.Win32;

namespace Keyless.App.Native;

/// <summary>Only the explicit tray command changes the current user's Windows login setting.</summary>
internal static class LoginLaunch
{
    private const string Run = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string Name = "Keyless";
    private static string Command => $"\"{Environment.ProcessPath}\" --tray";

    public static bool Enabled()
    {
        using var run = Registry.CurrentUser.OpenSubKey(Run);
        return string.Equals(run?.GetValue(Name) as string, Command, StringComparison.OrdinalIgnoreCase);
    }

    public static void Toggle()
    {
        if (Environment.ProcessPath == null) throw new InvalidOperationException();
        using var run = Registry.CurrentUser.CreateSubKey(Run);
        if (Enabled()) run.DeleteValue(Name, false);
        else run.SetValue(Name, Command);
    }
}
