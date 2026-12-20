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
    internal enum Editor { Rich, Nested, Plain, Switch }

    internal static async Task Run(string directory, Editor editor, Func<string> status, Func<bool> finished)
    {
        string edge = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
            "Microsoft", "Edge", "Application", "msedge.exe");
        Require(File.Exists(edge), "The Chromium integration fixture requires Edge");
        var key = Guid.NewGuid().ToString("N");
        var path = Path.Combine(directory, "recipient.html");
        var profile = Path.Combine(directory, "profile-" + key);
        string markup = editor switch
        {
            Editor.Nested => """<div class="ProseMirror" contenteditable="true" id="editor"><p>前后</p></div>""",
            Editor.Plain => """<textarea id="editor">前后</textarea>""",
            Editor.Switch => """<div role="textbox" contenteditable="true" id="editor">前后</div><div contenteditable="true" role="textbox" id="other">未动</div>""",
            _ => """<div role="textbox" contenteditable="true" id="editor" style="padding:40px">前后</div>"""
        };
        File.WriteAllText(path, $$"""
            <!doctype html><meta charset="utf-8"><title>{{key}} loading</title>
            {{markup}}
            <script>
              const target = document.querySelector('#editor');
              const other = document.querySelector('#other');
              const contents = () => target.value ?? target.textContent;
              let moved = false, invalid = false;
              const signal = value => document.title = "{{key}} " + value;
              const place = () => {
                if (!document.hasFocus() || moved || invalid || contents() !== '前后') return;
                target.focus();
                if (target.setSelectionRange) target.setSelectionRange(1, 1);
                else getSelection().collapse((target.querySelector('p') || target).firstChild, 1);
                signal("ready");
              };
              window.addEventListener('focus', place);
              setTimeout(place, 300);
              document.addEventListener('input', () => {
                if (other || invalid) { invalid = true; signal('wrong-editor'); return; }
                signal(contents() === '前让 Gemini 检查 Antigravity。后' ? 'accepted' : 'other-' + contents().length);
              });
              document.addEventListener('keydown', e => {
                if (e.key === 'Enter') { invalid = true; signal('ENTER'); }
                if (other && e.code === 'ControlRight' && !e.repeat)
                  setTimeout(() => {
                    moved = true;
                    other.focus();
                    if (!invalid && document.activeElement === other) signal('moved');
                  }, 750);
              });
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
            bool switching = editor == Editor.Switch;
            await ControlChecks.Hold(0xA3, 1, switching ? 1500 : 1100);
            string expected = switching ? "moved" : "accepted";
            for (int i = 0; i < 60 && (!finished() || State() != expected); i++) await Task.Delay(100);
            await Task.Delay(250);
            Require(finished() && State() == expected, $"Chromium {editor} failed ({State()}). {status()}");
            Console.WriteLine($"Chromium {editor} passed: {expected}.");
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
