using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using Keyless.App;
using Keyless.App.Native;

namespace Keyless.Probe;

internal static class ControlChecks
{
    // Integration check only, on the dedicated Windows runner, with no microphone or speech API.
    public static async Task RunAsync()
    {
        var host = new Window { Title = "Keyless test", Width = 280, Height = 100, Content = new TextBox() };
        host.Show();
        var hwnd = new WindowInteropHelper(host).Handle;
        host.Activate();
        for (int i = 0; i < 600 && InputTarget.GetForegroundWindow() != hwnd; i++) await Task.Delay(100);
        int starts = 0, finishes = 0, cancels = 0;
        using var trigger = new RightControl(() => starts++, cancelled => { if (cancelled) cancels++; else finishes++; });
        try
        {
            UiChecks.Require(trigger.Enable(hwnd), "Could not start the right Ctrl timer");
            await Task.Delay(200);
            void CheckTarget() => UiChecks.Require(InputTarget.GetForegroundWindow() == hwnd && InputTarget.IsOwnWindow(),
                "No input attempted outside the probe window");
            CheckTarget();
            await Hold(0xA2, 0, 360);
            UiChecks.Require(starts == 0, "Left Ctrl started dictation");
            CheckTarget();
            await Hold(0xA3, 1, 45);
            UiChecks.Require(starts == 0, "Tap started dictation");
            CheckTarget();
            await Hold(0xA3, 1, 480);
            UiChecks.Require(starts == 1 && finishes == 1 && cancels == 0,
                $"Right Ctrl should trigger once on hold and finish on release. Counts {starts}/{finishes}/{cancels}");
            Console.WriteLine("Physical key mapping passed: left Ctrl and tap ignored, right Ctrl held and released exactly once.");
        }
        finally { host.Close(); }
    }

    internal static async Task Hold(byte key, uint flags, int milliseconds)
    {
        try
        {
            keybd_event(key, 0x1D, flags, 0);
            await Task.Delay(milliseconds);
        }
        finally { keybd_event(key, 0x1D, flags | 2, 0); }
        await Task.Delay(160);
    }

    [DllImport("user32.dll")]
    private static extern void keybd_event(byte virtualKey, byte scanCode, uint flags, nuint extraInfo);
}
