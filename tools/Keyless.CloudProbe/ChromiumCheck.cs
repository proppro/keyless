using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Keyless.App.Native;
using static Keyless.Probe.UiChecks;

namespace Keyless.Probe;

// The input recipient is our own local HTML page in
// a temporary profile. Check the unique foreground page token before pressing either key.
internal static class ChromiumCheck
{
    internal enum Editor { Rich, Nested, Plain, Switch, Empty }

    internal static async Task Run(string directory, Editor editor, Func<string> status, Func<bool> finished,
        Func<Task>? start = null, Action? stop = null)
    {
        string edge = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
            "Microsoft", "Edge", "Application", "msedge.exe");
        if (start != null && Environment.GetEnvironmentVariable("KEYLESS_TEST_CHROMIUM") is { Length: > 0 } pathOverride)
            edge = pathOverride;
        Require(File.Exists(edge), "The Chromium integration fixture requires Edge");
        var key = Guid.NewGuid().ToString("N");
        var path = Path.Combine(directory, "recipient.html");
        var profile = Path.Combine(directory, "profile-" + key);
        string markup = editor switch
        {
            Editor.Empty => """<div class="ProseMirror" contenteditable="true" id="editor"><p><br></p></div>""",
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
              const empty = contents() === '';
              const framed = text => empty ? text : '前' + text + '后';
              let moved = false, invalid = false;
              const signal = value => document.title = "{{key}} " + value;
              const place = () => {
                if (!document.hasFocus() || moved || invalid || contents() !== framed('')) return;
                target.focus();
                if (empty) getSelection().collapse(target.querySelector('p'), 0);
                else if (target.setSelectionRange) target.setSelectionRange(1, 1);
                else getSelection().collapse((target.querySelector('p') || target).firstChild, 1);
                signal("ready");
              };
              window.addEventListener('focus', place);
              setTimeout(place, 300);
              document.addEventListener('input', e => {
                if (other && !moved && e.target === target && !invalid) return;
                if (contents() === framed('明天下午') && !moved && !invalid) { signal('partial'); return; }
                if (other || invalid) { invalid = true; signal('wrong-editor'); return; }
                signal(contents() === framed('让 Gemini 检查 Antigravity。') ? 'accepted' : 'other-' + contents().length);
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
            "--disable-default-apps", "--disable-background-networking", $"--user-data-dir={profile}", $"--app={new Uri(path).AbsoluteUri}" })
            info.ArgumentList.Add(argument);
        using var browser = Process.Start(info)!;
        nint recipient = 0;
        string State(bool checkForeground = true)
        {
            var hwnd = checkForeground ? InputTarget.GetForegroundWindow() : recipient;
            GetWindowThreadProcessId(hwnd, out uint owner);
            if (owner != browser.Id) return "unfocused";
            var title = new StringBuilder(200);
            GetWindowText(hwnd, title, title.Capacity);
            string text = title.ToString();
            if (!text.StartsWith(key + " ", StringComparison.Ordinal)) return "unready";
            if (recipient == 0) recipient = hwnd;
            if (hwnd != recipient) return "unfocused";
            return text[(key.Length + 1)..].Split(' ')[0];
        }
        try
        {
            // Only focus the just-created, unique test page. Some Windows builds
            // launch subsequent --app windows behind the shell.
            for (int i = 0, ready = 0; i < 160 && ready < 6; i++)
            {
                await Task.Delay(100);
                if (State() == "ready") { ready++; continue; }
                ready = 0;
                browser.Refresh();
                if (i % 10 == 5 && browser.MainWindowHandle != 0 &&
                    browser.MainWindowTitle.StartsWith(key + " ", StringComparison.Ordinal))
                    SetForegroundWindow(browser.MainWindowHandle);
            }
            await Task.Delay(350);
            Require(State() == "ready", $"No keys pressed: isolated browser not ready ({State()})");
            bool switching = editor == Editor.Switch;
            if (start == null) await ControlChecks.Hold(0xA3, 1, switching ? 1500 : 1100);
            else
            {
                var job = start();
                for (int i = 0; i < 75 && State() != "partial"; i++) await Task.Delay(40);
                var live = State();
                stop!();
                await job.WaitAsync(TimeSpan.FromSeconds(8));
                Require(live == "partial", $"Missing Chromium {editor} preview ({live}). {status()}");
            }
            // Once all input has stopped, observe only the original HWND and unique
            // title token. A later focus change must not cause another input attempt.
            string expected = switching ? "moved" : "accepted";
            for (int i = 0; i < 60 && (!finished() || State(false) != expected); i++) await Task.Delay(100);
            await Task.Delay(250);
            Require(finished() && State(false) == expected, $"Chromium {editor} failed ({State(false)}). {status()}");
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

    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(nint window);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowText(nint hwnd, StringBuilder text, int size);
    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(nint hwnd, out uint pid);
}
