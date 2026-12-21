using System;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;

namespace Keyless.InputCheck;

internal static class Checks
{
    // On a Windows desktop, exercise real UIA ranges on disposable, synthetic controls.
    internal static int Run(Application app)
    {
        int attempts = 0;
        if (Program.PickShortcut((m, v) => ++attempts == 1 && m == 0x4003 && v == 0x78)
            != "Ctrl + Alt + F9") return 20;
        if (Program.PickShortcut((m, v) => m == 0x4003 && v == 0x79) != "Ctrl + Alt + F10") return 21;
        if (Program.PickShortcut((m, v) => m == 0x4006 && v == 0x78) != "Ctrl + Shift + F9") return 22;
        attempts = 0;
        if (Program.PickShortcut((_, _) => { attempts++; return false; }) != null || attempts != 6) return 23;

        var plan = Scenario.All[0];
        if (plan.TryLocate("A[x]B A[y]B", out _) || plan.TryLocate("A[]B", out _) ||
            plan.TryLocate("A[key less]", out _) || plan.TryLocate("]BA[test", out _)) return 24;
        if (Probe.PasswordState(true) != "True" || Probe.PasswordState(false) != "False" ||
            Probe.PasswordState(System.Windows.Automation.AutomationElement.NotSupported) != "未知") return 25;
        foreach (var example in Scenario.All)
        {
            for (int n = 0; n < example.Words.Length; n++)
            {
                if (!example.TryLocate(example.Sample(n), out var word) || word != example.Words[n]) return 26;
            }
        }
        var input = new TextBox { Text = plan.Sample(0) };
        var other = new TextBox { Text = plan.Sample(1) };
        var password = new PasswordBox();
        var window = new Window
        {
            Content = new StackPanel { Children = { input, other, password } },
            Width = 340, Height = 180, Title = "Keyless UIA self-test"
        };
        window.ContentRendered += async (_, _) =>
        {
            try
            {
                var hwnd = new WindowInteropHelper(window).Handle;
                async Task<Probe> Read(Control control, Probe? first = null, Target? target = null, int? offset = null)
                {
                    window.Activate();
                    Keyboard.Focus(control);
                    if (control is TextBox box) box.CaretIndex = offset ?? box.Text.Length;
                    await Task.Delay(250);
                    return await Task.Run(() => Probe.Read(target, plan, hwnd, first, CancellationToken.None));
                }
                var first = await Read(input);
                if (!first.Matched) { app.Shutdown(11); return; }
                if (!first.Located || !first.Caret) { app.Shutdown(12); return; }
                input.Select(2, 8);
                input.SelectedText = "Keyless";
                var second = await Read(input, first);
                if (!second.Matched || !second.Changed || !second.Located || !second.Caret) { app.Shutdown(13); return; }
                var edgeOffset = await Read(input, first, offset: 3);
                if (!edgeOffset.Matched || !edgeOffset.Located || edgeOffset.Caret) { app.Shutdown(29); return; }
                if ((await Read(other, first)).Matched) { app.Shutdown(14); return; }
                if ((await Read(password)).Matched) { app.Shutdown(15); return; }
                input.Text = "unrelated";
                if ((await Read(input)).Matched) { app.Shutdown(16); return; }
                input.Text = plan.Sample(0);
                if ((await Read(input, null, Target.All[0])).Matched) { app.Shutdown(17); return; }
                var middle = await Read(input, offset: 3);
                if (!middle.Matched || middle.Caret) { app.Shutdown(27); return; }
                foreach (var scenario in Scenario.All)
                {
                    plan = scenario;
                    Probe? last = null;
                    for (int n = 0; n < plan.Words.Length; n++)
                    {
                        input.Text = plan.Sample(n);
                        last = await Read(input, last);
                        if (!last.Matched || !last.Anchor || !last.Located || (n > 0 && !last.Changed))
                        { app.Shutdown(28); return; }
                    }
                }
                input.Text = plan.Sample(0);
                input.IsReadOnly = true;
                if ((await Read(input)).Matched) { app.Shutdown(18); return; }
                var shell = new Program();
                shell.Show();
                await Task.Delay(200);
                shell.Close();
                app.Shutdown(0);
            }
            catch { app.Shutdown(19); }
        };
        return app.Run(window);
    }
}
