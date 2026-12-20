using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Keyless.App.Native;
using static Keyless.Probe.UiChecks;

namespace Keyless.Probe;

// GitHub's disposable Windows runner only. The input recipient is our own local HTML page in
// a temporary profile. Check the unique foreground page token before pressing either key.
internal static class ChromiumCheck
{
    internal static async Task Run(string directory, Func<string> status)
    {
        string edge = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
            "Microsoft", "Edge", "Application", "msedge.exe");
        Require(File.Exists(edge), "The Chromium integration fixture requires Edge");
        var key = Guid.NewGuid().ToString("N");
        var path = Path.Combine(directory, "recipient.html");
        var profile = Path.Combine(directory, "profile-" + key);
        File.WriteAllText(path, $$"""
            <!doctype html><meta charset="utf-8"><title>{{key}} loading</title>
            <div role="textbox" contenteditable="true" id="editor" style="padding:40px">前后</div>
            <script>
              const target = document.querySelector('#editor');
              const signal = value => document.title = "{{key}} " + value;
              const place = () => {
                if (!document.hasFocus() || target.textContent !== '前后') return;
                target.focus();
                getSelection().collapse(target.firstChild, 1);
                signal("ready");
              };
              window.addEventListener('focus', place);
              setTimeout(place, 300);
              target.addEventListener('input', () => signal(target.textContent === '前让 Gemini 检查 Antigravity。后'
                  ? 'accepted' : 'other-' + target.textContent.length));
              target.addEventListener('keydown', e => { if (e.key === 'Enter') signal('ENTER'); });
            </script>
            """);
        var info = new ProcessStartInfo(edge) { UseShellExecute = false };
        foreach (string argument in new[] { "--no-first-run", "--no-default-browser-check", "--disable-sync",
            "--disable-background-networking", $"--user-data-dir={profile}", $"--app={new Uri(path).AbsoluteUri}" })
            info.ArgumentList.Add(argument);
        using var browser = Process.Start(info)!;
        string State()
        {
            var hwnd = InputTarget.GetForegroundWindow();
            GetWindowThreadProcessId(hwnd, out uint owner);
            if (owner != browser.Id) return "unfocused";
            var title = new StringBuilder(200);
            GetWindowText(hwnd, title, title.Capacity);
            string text = title.ToString();
            return text.StartsWith(key + " ", StringComparison.Ordinal) ?
                text[(key.Length + 1)..].Split(' ')[0] : "unready";
        }
        try
        {
            for (int i = 0; i < 160 && State() != "ready"; i++) await Task.Delay(100);
            await Task.Delay(350);
            Require(State() == "ready", $"No keys pressed: isolated browser not ready ({State()})");
            await ControlChecks.Hold(0xA3, 1, 1100);
            for (int i = 0; i < 60 && State() != "accepted"; i++) await Task.Delay(100);
            await Task.Delay(250);
            Require(State() == "accepted", $"Chromium editor failed ({State()}). {status()}");
            Console.WriteLine("Chromium contenteditable passed: right Ctrl, mixed Chinese/English at the original caret.");
        }
        finally
        {
            if (!browser.HasExited)
            {
                browser.CloseMainWindow();
                if (!browser.WaitForExit(2500)) browser.Kill(entireProcessTree: true);
            }
        }
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowText(nint hwnd, StringBuilder text, int size);
    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(nint hwnd, out uint pid);
}
