using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Interop;
using Keyless.App.Native;
using Keyless.Core;
using static Keyless.Probe.UiChecks;

namespace Keyless.Probe;

internal static class AdaptiveChecks
{
    // Emulate a custom editor with an accessible pane but no ValuePattern/TextPattern.
    private sealed class CustomEditor : TextBox
    {
        protected override AutomationPeer OnCreateAutomationPeer() => new OpaquePeer(this);
        private sealed class OpaquePeer(CustomEditor owner) : FrameworkElementAutomationPeer(owner)
        {
            protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Pane;
            protected override string GetClassNameCore() => "CustomEditor";
            public override object? GetPattern(PatternInterface patternInterface) => null;
        }
    }

    [DllImport("user32.dll")]
    private static extern void NotifyWinEvent(uint kind, nint hwnd, int obj, int child);

    internal static async Task Exercise()
    {
        var editor = new TextBox();
        var opaque = new CustomEditor { Text = "前后" };
        var password = new PasswordBox();
        var readOnly = new TextBox { IsReadOnly = true };
        var host = new Window
        {
            Width = 300, Height = 240, Title = "Isolated Keyless input checks",
            Content = new StackPanel { Children = { editor, opaque, password, readOnly } }
        };
        Application.Current.MainWindow = host;
        host.Show();
        host.Activate();
        var hwnd = new WindowInteropHelper(host).Handle;
        async Task Focus(Control box)
        {
            box.Focus();
            await Task.Delay(200);
            Require(box.IsKeyboardFocused && InputTarget.GetForegroundWindow() == hwnd, "Fixture is not focused");
        }
        try
        {
            await Focus(editor);
            using (var destination = new InputTarget.DictationTarget(hwnd))
            {
                Require(await destination.CanStartOnlineAsync(), "Could not verify editor");
                NotifyWinEvent(0x8005, hwnd, -4, 0);
                UIElementAutomationPeer.CreatePeerForElement(editor)?.RaiseAutomationEvent(AutomationEvents.AutomationFocusChanged);
                await Task.Delay(180);
                var outcome = await destination.TryInsertAsync("保留", false, default, () => host.IsActive);
                await Task.Delay(130);
                Require(outcome == DeliveryResult.Inserted && editor.Text == "保留", $"Duplicate focus revoked input: {outcome}, window={destination.LeftWindow}, moved={destination.Moved}, cause={destination.Movement}");
            }
            using (var changed = new InputTarget.DictationTarget(hwnd))
            {
                Require(await changed.CanStartOnlineAsync(), "Could not arm change check");
                await Focus(opaque);
                var outcome = await changed.TryInsertAsync("禁止", true, default, () => host.IsActive);
                Require(outcome == DeliveryResult.FocusChanged && opaque.Text == "前后", $"Different editor got input: {outcome}");
            }
            await Focus(editor);
            using (var returned = new InputTarget.DictationTarget(hwnd))
            {
                Require(await returned.CanStartOnlineAsync(), "Could not arm focus return");
                await Focus(readOnly);
                await Focus(editor);
                var outcome = await returned.TryInsertAsync("禁止", false, default, () => host.IsActive);
                Require(outcome == DeliveryResult.FocusChanged && editor.Text == "保留", $"Focus return permitted delivery: {outcome}");
            }
            await Focus(password);
            using (var blocked = new InputTarget.DictationTarget(hwnd))
            {
                Require(!await blocked.CanStartOnlineAsync() && blocked.Protected, "A password field started ASR");
                var outcome = await blocked.TryInsertAsync("禁止", true, default, () => host.IsActive);
                Require(outcome != DeliveryResult.Inserted && password.SecurePassword.Length == 0, "Pasted into password");
            }
            await Focus(readOnly);
            using (var blocked = new InputTarget.DictationTarget(hwnd))
            {
                Require(await blocked.CanStartOnlineAsync(), "Read-only field must allow a manual draft");
                var outcome = await blocked.TryInsertAsync("禁止", true, default, () => host.IsActive);
                Require(outcome != DeliveryResult.Inserted, "Pasted into read-only input");
            }
            await Focus(opaque);
            opaque.CaretIndex = 1;
            using (var target = new InputTarget.DictationTarget(hwnd))
            {
                Require(await target.CanStartOnlineAsync(), "Opaque target lost speech");
                var outcome = await target.TryInsertAsync("Gemini", true, default, () => host.IsActive);
                await Task.Delay(250);
                Require(outcome == DeliveryResult.Inserted && opaque.Text == "前Gemini后", $"Opaque paste failed: {outcome}, length={opaque.Text.Length}, reason={target.Movement}");
                Require(await target.TryInsertAsync("重复", true, default, () => host.IsActive) == DeliveryResult.ManualOnly,
                    "Pasted twice");
            }
            Console.WriteLine("Adaptive checks passed: duplicate focus, changed editor, password, read-only and custom paste.");
        }
        finally { host.Close(); }
    }
}
