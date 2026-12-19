using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using Keyless.App;
using Keyless.App.Native;
using Keyless.Core;

namespace Keyless.Probe;

internal static class InputChecks
{
    // Explicit desktop integration check. Send only a fixed test string to a textbox in this process.
    public static async Task Exercise(bool waitForFocus)
    {
        var recipient = new TextBox { Text = "前后" };
        var other = new TextBox();
        var password = new PasswordBox();
        var panel = new StackPanel();
        panel.Children.Add(recipient);
        panel.Children.Add(other);
        panel.Children.Add(password);
        var host = new Window
        {
            WindowStartupLocation = WindowStartupLocation.Manual,
            Left = -20000, Top = -20000, Width = 320, Height = 140, ShowInTaskbar = waitForFocus,
            Title = "Keyless integration test", Content = panel
        };
        host.Show();
        try
        {
            var hwnd = new WindowInteropHelper(host).Handle;
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            host.Activate();
            for (int i = 0; i < (waitForFocus ? 3600 : 40) && InputTarget.GetForegroundWindow() != hwnd; i++)
                await Task.Delay(25);
            recipient.Focus();
            recipient.CaretIndex = 1;
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            void CheckFocus(IInputElement expected)
            {
                UiChecks.Require(InputTarget.GetForegroundWindow() == hwnd && InputTarget.IsOwnWindow()
                    && Keyboard.FocusedElement == expected,
                    $"No input attempted: test host active={host.IsActive}, foreground={InputTarget.GetForegroundWindow() == hwnd}, field focused={Keyboard.FocusedElement == expected}.");
            }
            CheckFocus(recipient);
            using var destination = InputTarget.Capture();
            UiChecks.Require(await destination.CanStartOnlineAsync() && await destination.StillEditableAsync(),
                "Could not verify the test field for optional history");
            var strip = new OverlayWindow();
            try
            {
                strip.Begin();
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                CheckFocus(recipient);
                destination.ObserveFocus();
                Console.WriteLine("Voice bar preserved the test field focus.");
            }
            finally { strip.Close(); }
            CheckFocus(recipient);
            const string sample = "无键 GitHub 123。";
            var outcome = await destination.TryInsertAsync(sample, default);
            UiChecks.Require(outcome == DeliveryResult.Inserted, $"Input verification failed: {outcome}");
            await Task.Delay(120);
            UiChecks.Require(recipient.Text == "前" + sample + "后", "Text did not arrive at the caret.");
            Console.WriteLine("Unicode text arrived at the original caret.");
            recipient.Select(1, sample.Length);
            var source = destination.Source ?? throw new InvalidOperationException("No correction target");
            UiChecks.Require(await source.ReadSelectionAsync() == sample, "Expected only the test selection");

            using var changed = InputTarget.Capture();
            await Task.Delay(120);
            other.Focus();
            CheckFocus(other);
            UiChecks.Require(await source.ReadSelectionAsync() is null, "Selection escaped original control");
            UiChecks.Require(!await changed.StillEditableAsync(), "History followed a different input field");
            outcome = await changed.TryInsertAsync(sample, default);
            UiChecks.Require(outcome == DeliveryResult.FocusChanged && other.Text.Length == 0,
                "Control focus change was not respected.");
            // Let the previous focus event drain before starting a new hold.
            await Task.Delay(150);
            CheckFocus(other);
            using var returned = InputTarget.Capture();
            UiChecks.Require(await returned.CanStartOnlineAsync(), "Second field was not initially eligible");
            recipient.Focus();
            other.Focus();
            await Task.Delay(120);
            outcome = await returned.TryInsertAsync(sample, default);
            UiChecks.Require(outcome == DeliveryResult.FocusChanged && other.Text.Length == 0,
                $"Returning to the original field must not restore permission: {outcome}.");
            UiChecks.Require(!await returned.StillEditableAsync(), "Focus return permitted history");
            password.Focus();
            CheckFocus(password);
            // The preceding focus change can still be queued in UI Automation.
            // A pending event and a password check are both reasons to deny this first attempt.
            using (var switching = InputTarget.Capture())
            {
                UiChecks.Require(!await switching.CanStartOnlineAsync(), "Password switch allowed an online request");
                outcome = await switching.TryInsertAsync(sample, default);
                UiChecks.Require(outcome is DeliveryResult.CannotVerify or DeliveryResult.FocusChanged
                    && password.SecurePassword.Length == 0, $"Password switch allowed delivery: {outcome}");
            }
            // A stable password field must also fail independently of a focus change.
            await Task.Delay(150);
            CheckFocus(password);
            using var secret = InputTarget.Capture();
            UiChecks.Require(!await secret.CanStartOnlineAsync() && !await secret.StillEditableAsync(),
                "A password field permitted history or an online request");
            outcome = await secret.TryInsertAsync(sample, default);
            UiChecks.Require(outcome == DeliveryResult.CannotVerify && password.SecurePassword.Length == 0,
                $"Password exclusion failed: {outcome}, length={password.SecurePassword.Length}.");
            Console.WriteLine("Focus change and password checks passed.");

            using var first = new Hotkeys(hwnd);
            using var second = new Hotkeys(hwnd);
            UiChecks.Require(first.Bind(Shortcut.CtrlAltSpace), "Default shortcut is occupied.");
            UiChecks.Require(!second.Bind(Shortcut.CtrlAltSpace), "Shortcut conflict was not detected.");
            first.SetCancel(true);
            UiChecks.Require(first.CanCancel, "Esc registration failed.");
            first.SetCancel(false);
            Console.WriteLine("Default shortcut, conflict and Escape checks passed.");
        }
        finally { host.Close(); }
    }
}
