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

        var input = new TextBox { Text = Probe.Before };
        var other = new TextBox { Text = Probe.After };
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
                async Task<Probe> Read(Control control, Probe? first = null, int index = -1)
                {
                    window.Activate();
                    Keyboard.Focus(control);
                    if (control is TextBox box) box.CaretIndex = box.Text.Length;
                    await Task.Delay(250);
                    return await Task.Run(() => Probe.Read(index, hwnd, first, CancellationToken.None));
                }
                var first = await Read(input);
                if (!first.Matched) { app.Shutdown(11); return; }
                if (!first.Located || !first.Caret) { app.Shutdown(12); return; }
                input.Select(2, 8);
                input.SelectedText = "Keyless";
                var second = await Read(input, first);
                if (!second.Matched || !second.Changed || !second.Located) { app.Shutdown(13); return; }
                if ((await Read(other, first)).Matched) { app.Shutdown(14); return; }
                if ((await Read(password)).Matched) { app.Shutdown(15); return; }
                input.Text = "unrelated";
                if ((await Read(input)).Matched) { app.Shutdown(16); return; }
                input.Text = Probe.Before;
                if ((await Read(input, null, 0)).Matched) { app.Shutdown(17); return; }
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
