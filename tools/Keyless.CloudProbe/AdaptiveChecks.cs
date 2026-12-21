using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Input;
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

    private sealed class VirtualEditor : Control
    {
        public int PasteCount { get; private set; }
        public string Typed { get; private set; } = "";
        public bool ReportsFocus { get; set; } = true;
        protected override void OnTextInput(TextCompositionEventArgs e)
        {
            Typed += e.Text;
            e.Handled = true;
        }
        protected override AutomationPeer OnCreateAutomationPeer() => new VirtualPeer(this);
        private sealed class VirtualPeer(VirtualEditor owner) : FrameworkElementAutomationPeer(owner)
        {
            protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Pane;
            protected override string GetClassNameCore() => "VirtualInput";
            protected override bool HasKeyboardFocusCore() => ((VirtualEditor)Owner).ReportsFocus && base.HasKeyboardFocusCore();
        }
        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.Key == Key.V && Keyboard.Modifiers == ModifierKeys.Control)
            {
                PasteCount++;
                e.Handled = true;
            }
        }
    }

    [DllImport("user32.dll")]
    private static extern void NotifyWinEvent(uint kind, nint hwnd, int obj, int child);

    [DllImport("user32.dll")]
    private static extern bool CreateCaret(nint hwnd, nint bitmap, int width, int height);
    [DllImport("user32.dll")]
    private static extern bool ShowCaret(nint hwnd);
    [DllImport("user32.dll")]
    private static extern bool DestroyCaret();

    internal static async Task Exercise()
    {
        var editor = new TextBox();
        var opaque = new CustomEditor { Text = "前后" };
        var virtualBox = new VirtualEditor { Focusable = true, Height = 34, Width = 210 };
        var password = new PasswordBox();
        var readOnly = new TextBox { IsReadOnly = true };
        var host = new Window
        {
            Width = 300, Height = 240, Title = "Isolated Keyless input checks",
            Content = new StackPanel { Children = { editor, opaque, password, readOnly, virtualBox } }
        };
        Application.Current.MainWindow = host;
        host.Show();
        host.Activate();
        for (int i = 0; i < 600 && InputTarget.GetForegroundWindow() != new WindowInteropHelper(host).Handle; i++) await Task.Delay(100);
        var hwnd = new WindowInteropHelper(host).Handle;
        async Task Focus(Control box)
        {
            box.Focus();
            await Task.Delay(200);
            Require(box.IsKeyboardFocused && InputTarget.GetForegroundWindow() == hwnd, $"Fixture is not focused: active {host.IsActive}, keyboard {box.IsKeyboardFocused}, foreground {InputTarget.GetForegroundWindow() == hwnd}");
        }
        try
        {
            await Focus(editor);
            using (var destination = new InputTarget.DictationTarget(hwnd, Console.WriteLine))
            {
                Require(await destination.CanStartOnlineAsync(), "Could not verify editor");
                NotifyWinEvent(0x8005, hwnd, -4, 0);
                UIElementAutomationPeer.CreatePeerForElement(editor)?.RaiseAutomationEvent(AutomationEvents.AutomationFocusChanged);
                await Task.Delay(180);
                var outcome = await destination.TryInsertAsync("保留", false, default, () => host.IsActive);
                await Task.Delay(550);
                Require(outcome == DeliveryResult.Inserted && editor.Text == "保留", $"Duplicate focus check: {outcome}, text length={editor.Text.Length}, focused={editor.IsKeyboardFocused}, window={destination.LeftWindow}, moved={destination.Moved}, cause={destination.Movement}");
            }
            editor.Text = "Keyless，修改key less版本";
            editor.CaretIndex = editor.Text.Length - 2;
            using (var tracking = new InputTarget.DictationTarget(hwnd))
            {
                Require(await tracking.CanStartOnlineAsync(), "Unable to acquire test editor");
                var watch = tracking.Watch ?? throw new Exception("Missing watch identity");
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(9));
                var seen = new List<string>();
                var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                var observing = watch.WatchAsync("key less", s => { seen.Add(s); started.TrySetResult(); }, timeout.Token);
                await started.Task.WaitAsync(timeout.Token);
                editor.Text = "Keyless，修改Keyles版本";
                editor.CaretIndex = editor.Text.Length - 2;
                await Task.Delay(650);
                editor.Text = "Keyless，修改Keyless版本";
                editor.CaretIndex = editor.Text.Length - 2;
                await observing;
                Require(seen.SequenceEqual(["key less", "Keyless"]), "Expected just the inserted term and final correction");
                await Focus(password);
                await watch.WatchAsync("key less", _ => throw new Exception("Retargeted after focus loss"), timeout.Token);
            }
            editor.Text = "保留";
            await Focus(editor);
            using (var changed = new InputTarget.DictationTarget(hwnd, Console.WriteLine))
            {
                Require(await changed.CanStartOnlineAsync(), "Could not arm change check");
                await Focus(opaque);
                var outcome = await changed.TryInsertAsync("禁止", true, default, () => host.IsActive);
                Require(outcome == DeliveryResult.FocusChanged && opaque.Text == "前后", $"Different editor got input: {outcome}");
            }
            await Focus(editor);
            using (var returned = new InputTarget.DictationTarget(hwnd, Console.WriteLine))
            {
                Require(await returned.CanStartOnlineAsync(), "Could not arm focus return");
                await Focus(readOnly);
                await Focus(editor);
                var outcome = await returned.TryInsertAsync("禁止", false, default, () => host.IsActive);
                Require(outcome == DeliveryResult.FocusChanged && editor.Text == "保留", $"Focus return permitted delivery: {outcome}");
            }
            await Focus(password);
            using (var blocked = new InputTarget.DictationTarget(hwnd, Console.WriteLine))
            {
                Require(!await blocked.CanStartOnlineAsync() && blocked.Protected, "A password field started ASR");
                var outcome = await blocked.TryInsertAsync("禁止", true, default, () => host.IsActive);
                Require(outcome != DeliveryResult.Inserted && password.SecurePassword.Length == 0, "Pasted into password");
            }
            await Focus(readOnly);
            using (var blocked = new InputTarget.DictationTarget(hwnd, Console.WriteLine))
            {
                Require(await blocked.CanStartOnlineAsync(), "Read-only field must allow a manual draft");
                var outcome = await blocked.TryInsertAsync("禁止", true, default, () => host.IsActive);
                Require(outcome != DeliveryResult.Inserted, "Pasted into read-only input");
            }
            await Focus(opaque);
            opaque.CaretIndex = 1;
            using (var target = new InputTarget.DictationTarget(hwnd, Console.WriteLine))
            {
                Require(await target.CanStartOnlineAsync(), "Opaque target lost speech");
                var outcome = await target.TryInsertAsync("Gemini", true, default, () => host.IsActive);
                await Task.Delay(250);
                Require(outcome == DeliveryResult.Inserted && opaque.Text == "前Gemini后", $"Opaque paste failed: {outcome}, length={opaque.Text.Length}, reason={target.Movement}");
                Require(await target.TryInsertAsync("重复", true, default, () => host.IsActive) == DeliveryResult.ManualOnly,
                    "Pasted twice");
            }
            await Focus(virtualBox);
            var manual = new InputTarget.DictationTarget(hwnd, Console.WriteLine);
            using (manual)
            {
                Require(await manual.CanStartOnlineAsync() && manual.Opaque, "Custom drawing was not treated as opaque");
                Require(await manual.TryInsertAsync("手动", false, default, () => true) == DeliveryResult.CannotVerify,
                    "An opaque control received unsolicited keys");
            }
            Require(virtualBox.PasteCount == 0, "Unknown host received automatic paste");
            await Focus(editor);
            editor.AcceptsReturn = true;
            editor.Text = "前后";
            editor.CaretIndex = 1;
            using (var multiple = new InputTarget.DictationTarget(hwnd, Console.WriteLine))
            {
                Require(await multiple.CanStartOnlineAsync(), "Cannot acquire multiline target");
                var result = await multiple.TryInsertAsync("1. 测试\n2. 更新", false, default, () => host.IsActive);
                Require(result == DeliveryResult.Inserted && editor.Text == "前1. 测试\r\n2. 更新后",
                    $"Multiline insertion failed: {result}, {multiple.Movement}, length={editor.Text.Length}");
            }
            await Focus(virtualBox);
            virtualBox.ReportsFocus = false;
            Require(CreateCaret(hwnd, 0, 1, 18), "Cannot establish native caret");
            try
            {
                Require(ShowCaret(hwnd), "Cannot show native caret");
                using var native = new InputTarget.DictationTarget(hwnd, Console.WriteLine);
                Require(await native.CanStartOnlineAsync() && !native.Opaque, "Native caret lost to a generic UIA pane");
                var result = await native.TryInsertAsync("Test", false, default, () => host.IsActive);
                await Task.Delay(200);
                Require(result == DeliveryResult.Inserted && virtualBox.Typed == "Test",
                    $"Custom native caret did not receive one keyboard batch: {result}");
            }
            finally { DestroyCaret(); }
            Console.WriteLine("Custom native caret without UIA keyboard focus passed.");
            Console.WriteLine("Automatic multiline paste at the original caret passed.");
            Console.WriteLine("Adaptive checks passed: duplicate focus, changed editor, password, read-only and custom paste.");
        }
        finally { host.Close(); }
    }
}
