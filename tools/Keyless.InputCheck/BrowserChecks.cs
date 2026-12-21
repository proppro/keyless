using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Runtime.InteropServices;

namespace Keyless.InputCheck;

// CI only. A private profile opens our local, synthetic editor. No real website,
// user profile, clipboard, or simulated system keystrokes are involved.
internal static class BrowserChecks
{
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowText(IntPtr hwnd, StringBuilder title, int count);

    internal static int Run(string browser)
    {
        string relative = browser == "Edge" ? @"Microsoft\Edge\Application\msedge.exe" :
            @"Google\Chrome\Application\chrome.exe";
        var exe = new[] { Environment.SpecialFolder.ProgramFilesX86, Environment.SpecialFolder.ProgramFiles }
            .Select(x => Path.Combine(Environment.GetFolderPath(x), relative)).First(File.Exists);
        var plan = Scenario.All[3];
        var target = Target.All.Single(x => x.Label == browser);
        var key = Guid.NewGuid().ToString("N");
        var folder = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), key)).FullName;
        var path = Path.Combine(folder, "sample.html");
        File.WriteAllText(path, $$"""
            <!doctype html><meta charset="utf-8"><title>Starting</title>
            <div role="textbox" contenteditable="true" id="box">{{plan.Sample(0)}}</div>
            <script>
            const box = document.querySelector('#box');
            function show(n) {
              box.focus();
              getSelection().collapse(box.firstChild,box.textContent.length);
              document.title = '{{key}}.'+n;
            }
            setTimeout(()=>show(0),500);
            setTimeout(()=>{
              box.firstChild.replaceData(box.textContent.indexOf('key less'),8,'Keyless');
              show(1);
            },5500);
            </script>
            """, Encoding.UTF8);
        var start = new ProcessStartInfo(exe, "--no-first-run --no-default-browser-check --disable-sync " +
            $"--disable-background-networking --user-data-dir=\"{folder}\\profile\" --app=\"{new Uri(path).AbsoluteUri}\"")
            { UseShellExecute = false };
        using var proc = Process.Start(start)!;
        try
        {
            Probe? prior = null;
            for (int n = 0; n < 2; n++)
            {
                var timer = Stopwatch.StartNew();
                Probe? result = null;
                while (timer.ElapsedMilliseconds < 15000)
                {
                    Thread.Sleep(200);
                    var hwnd = Probe.GetForegroundWindow();
                    Probe.GetWindowThreadProcessId(hwnd, out int pid);
                    if (pid != proc.Id) continue;
                    var title = new StringBuilder(128);
                    GetWindowText(hwnd, title, title.Capacity);
                    if (!title.ToString().StartsWith(key + "." + n, StringComparison.Ordinal)) continue;
                    result = Probe.Read(target, plan, hwnd, prior, CancellationToken.None);
                    if (result.Matched) break;
                }
                using var output = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false)) { AutoFlush = true };
                output.WriteLine($"{browser} {n}: matched={result?.Matched} anchored={result?.Located} end={result?.Caret} tracked={result?.Tracked} {result?.Result} {result?.Details}");
                if (result == null || !result.Matched || !result.Anchor || !result.Located || n == 1 && !result.Changed)
                    return 31 + n;
                prior = result;
            }
            return 0;
        }
        finally
        {
            if (!proc.HasExited) proc.CloseMainWindow();
            if (proc.WaitForExit(3000))
            {
                try { Directory.Delete(folder, true); } catch (IOException) { }
            }
        }
    }
}
