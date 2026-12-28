using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Keyless.App;
using Keyless.App.Audio;
using Keyless.Core;

namespace Keyless.Probe;

internal static partial class UiChecks
{
    [STAThread]
    public static int Main(string[] args)
    {
        if (args is ["--measure", _, _] or ["--measure-packaged", _, _, _])
            return MeasureSuite(args[1], int.Parse(args[2]), args.Length == 4 ? args[3] : null);
        if (args is ["--compare-packaged", _, _, _, _, _])
            return MeasureSuite(args[1], int.Parse(args[2]), args[3], Path.GetFullPath(args[4]), args[5]);
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.Resources.MergedDictionaries.Add(new ResourceDictionary
        {
            Source = new Uri("pack://application:,,,/Keyless;component/CloudTheme.xaml")
        });
        app.Resources.MergedDictionaries.Add(new ResourceDictionary
        {
            Source = new Uri("pack://application:,,,/Keyless;component/ThemeLight.xaml")
        });
        var status = 1;
        app.Startup += async (_, _) =>
        {
            try
            {
                if (args is ["--metric-child", var folderName, var profileName, var startTicks])
                    await MeasureDesktop(folderName, profileName, long.Parse(startTicks));
                else if (args is ["--stress", var cycles]) await StressDesktop(int.Parse(cycles));
                else if (args is ["--mic-timing"]) await MicrophoneTiming.MeasureAsync();
                else if (args is ["--recipient"]) await Recipient(Phrase);
                else if (args is ["--recipient-list"]) await Recipient(ListPhrase);
                else if (args is ["--test-model-download", var audio]) await VerifyModelDownload(audio);
                else if (args is ["--test-offline", var source, var models]) await TestOffline(source, models);
                else if (args is ["--live-qwen", var recording, var directory]) await LiveSeed(recording, directory, true);
                else if (args is ["--live-qwen-recipient", var pathQwen]) await LiveRecipient(pathQwen, true);
                else if (args is ["--live-seed", var sample, var images]) await LiveSeed(sample, images);
                else if (args is ["--live-seed-recipient", var folder]) await LiveRecipient(folder);
                else if (args is ["--stream"]) await CheckStream();
                else if (args is ["--stream-browser"]) await BrowserStream();
                else if (args is ["--recipient-stream", var scenario]) await Recipient(Phrase, scenario);
                else if (args is ["--multiline"]) await MultilineDelivery();
                else if (args is ["--delivery"])
                {
                    await AdaptiveChecks.Exercise();
                    await MultilineDelivery();
                }
                else if (args is ["--window"]) await WindowTransitions();
                else if (args is ["--idle"]) await MeasureIdle();
                else if (args is ["--ptt"]) await CheckPushToTalk();
                else if (args is ["--input"])
                {
                    await ControlChecks.RunAsync();
                    await InputChecks.Exercise(false);
                    await CheckStream();
                    await AdaptiveChecks.Exercise();
                    await MultilineDelivery();
                    await CheckPushToTalk();
                }
                else if (args is ["--live-limits", var path])
                {
                    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
                    var live = await CloudWindow.QueryCodexAsync(timeout.Token);
                    Console.WriteLine($"Codex primary {live.Primary.Remaining}% secondary {live.Secondary?.Remaining}%");
                    await CheckAsync(path, live);
                }
                else await CheckAsync(args[0]);
                status = 0;
            }
            catch (Exception ex) { Console.Error.WriteLine(ex); }
            finally { Keyless.App.Native.InputTarget.StopFocusNotifications(); app.Shutdown(); }
        };
        app.Run();
        return status;
    }

    public static void Require(bool value, string message)
    {
        if (!value) throw new InvalidOperationException(message);
    }

    private static async Task WindowTransitions()
    {
        var directory = Directory.CreateTempSubdirectory();
        var window = new CloudWindow(directory.FullName, false);
        try
        {
            Show(window);
            window.Editor.Text = "窗口状态回归";
            window.ExpandBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            async Task Check(Button button, WindowState state)
            {
                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                for (int i = 0; i < 80 && window.WindowState != state; i++) await Task.Delay(25);
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                Require(window.WindowState == state && window.Editor.Text == "窗口状态回归", $"Transition to {state} failed");
                window.UpdateLayout();
                Console.WriteLine($"Window {state}, content {window.WindowBody.ActualWidth} x {window.WindowBody.ActualHeight}, inset {window.WindowBody.Margin}");
                if (state == WindowState.Maximized)
                {
                    var work = OverlayWindow.WorkArea(new System.Windows.Interop.WindowInteropHelper(window).Handle)!.Value;
                    var origin = window.WindowBody.PointToScreen(default);
                    var end = window.WindowBody.PointToScreen(new Point(window.WindowBody.ActualWidth, window.WindowBody.ActualHeight));
                    Require(origin.X >= work.Left - 1 && origin.Y >= work.Top - 1 &&
                            end.X <= work.Right + 1 && end.Y <= work.Bottom + 1, "Maximized window clipped");
                }
            }
            await Check(window.MaximizeButton, WindowState.Maximized);
            await Check(window.MaximizeButton, WindowState.Normal);
            await Check(window.MinimizeButton, WindowState.Minimized);
            SystemCommands.RestoreWindow(window);
            await Task.Delay(400);
            Require(window.WindowState == WindowState.Normal && window.IsVisible, "Restore after minimize");
        }
        finally { window.Close(); directory.Delete(true); }
    }

    private static async Task MeasureIdle()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            new ConnectionStore(Path.Combine(root.FullName, "qwen.dat"))
                .Write(new Connection { Workspace = "test", SpeechKey = "synthetic-key" });
            var window = new CloudWindow(root.FullName, true, () => new TestCapture(), new SyntheticSpeech());
            window.Show();
            await Task.Delay(3000);
            using var process = Process.GetCurrentProcess();
            var before = process.TotalProcessorTime;
            var watch = Stopwatch.StartNew();
            await Task.Delay(6000);
            process.Refresh();
            double cpu = 100 * (process.TotalProcessorTime - before) / watch.Elapsed / Environment.ProcessorCount;
            Console.WriteLine($"Configured probe (synthetic service): working set {process.WorkingSet64} private {process.PrivateMemorySize64} bytes, CPU {cpu:F3}% across {Environment.ProcessorCount} processors");
        }
        finally { root.Delete(true); }
    }

    // Dedicated child window for an actual external caret. Never interact with an existing application.
    private const string Phrase = "明天检查 GitHub。";
    private const string ListPhrase = "1. 修复输入\r\n2. 更新设置。";
    private static async Task MultilineDelivery()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var prefs = new PreferencesStore(Path.Combine(root.FullName, "settings.json"));
            prefs.Save(new() { Mode = DictationMode.Structured });
            var speech = new SyntheticSpeech { Source = "第一，修复输入，第二，更新设置。" };
            var shell = new CloudWindow(root.FullName, false, () => new TestCapture(), speech);
            Application.Current.MainWindow = shell;
            Show(shell);
            shell.InputTrace = message => Console.WriteLine("Input trace " + message);
            using var child = Process.Start(new ProcessStartInfo(Environment.ProcessPath!, "--recipient-list")
            {
                UseShellExecute = false, RedirectStandardOutput = true, CreateNoWindow = true
            })!;
            try
            {
                Require(await child.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(10)) == "READY",
                    "Multiline recipient not ready");
                child.Refresh();
                Require(child.MainWindowHandle != 0 && child.MainWindowHandle == Keyless.App.Native.InputTarget.GetForegroundWindow(),
                    "Refusing to simulate delivery outside the dedicated recipient");
                var job = shell.BeginAsync(true);
                await Task.WhenAny(speech.Started.Task, job).WaitAsync(TimeSpan.FromSeconds(4));
                Require(speech.Started.Task.IsCompleted, "Speech did not start: " + shell.Notice.Text);
                await WaitForCapture(shell);
                shell.End(false);
                await job.WaitAsync(TimeSpan.FromSeconds(6));
                await child.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(16));
                Require(child.ExitCode == 0 && !shell.Result.IsVisible && shell.Editor.Text.Length == 0,
                    "Structured dictation failed or opened a preview");
                Console.WriteLine("Structured external dictation inserted once without a preview.");
            }
            finally { if (!child.HasExited) child.Kill(); shell.Close(); }
        }
        finally { root.Delete(true); }
    }

    private static async Task BrowserStream()
    {
        var root = Directory.CreateTempSubdirectory();
        var speech = new SyntheticSpeech { Source = "让吉米尼检查anti gravity。" };
        new PreferencesStore(Path.Combine(root.FullName, "settings.json")).Save(new() { UsePaste = true });
        var shell = new CloudWindow(root.FullName, false, () => new TestCapture(), speech);
        Application.Current.MainWindow = shell;
        Show(shell);
        shell.InputTrace = message => Console.WriteLine("Stream " + message);
        try
        {
            foreach (var editor in new[] { ChromiumCheck.Editor.Empty, ChromiumCheck.Editor.Rich, ChromiumCheck.Editor.Nested, ChromiumCheck.Editor.Plain })
            {
                shell.Activate();
                await Task.Delay(200);
                await ChromiumCheck.Run(root.FullName, editor, () => shell.Notice.Text, () => !shell.CaptureReady,
                    () => shell.BeginAsync(true), () => shell.End(false));
            }
        }
        finally
        {
            shell.Close();
            try { root.Delete(true); } catch (IOException) { Console.WriteLine("Test profile still in use."); }
        }
    }

    private static async Task CheckStream()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            foreach (var scenario in new[] { "finish", "paste", "cancel", "switch" })
            {
                new PreferencesStore(Path.Combine(root.FullName, "settings.json")).Save(new() { UsePaste = scenario == "paste" });
                var speech = new SyntheticSpeech { Source = "明天检查github。" };
                var shell = new CloudWindow(root.FullName, false, () => new TestCapture(), speech);
                Application.Current.MainWindow = shell;
                Show(shell);
                shell.InputTrace = message => Console.WriteLine("Stream " + message);
                using var child = Process.Start(new ProcessStartInfo(Environment.ProcessPath!, "--recipient-stream " + scenario)
                {
                    UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardInput = true, CreateNoWindow = true
                })!;
                try
                {
                    async Task Signal(string expected)
                    {
                        var actual = await child.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(6));
                        Require(actual == expected, $"{scenario}: expected {expected}, got {actual}");
                    }
                    async Task WaitCaption(string expected)
                    {
                        for (int i = 0; i < 60 && shell.RecordingOverlay?.LiveCaption.Text != expected; i++)
                            await Task.Delay(50);
                        Require(shell.RecordingOverlay?.LiveCaption.Text == expected,
                            $"{scenario}: expected capsule caption '{expected}', got '{shell.RecordingOverlay?.LiveCaption.Text}'");
                    }
                    await Signal("READY");
                    child.Refresh();
                    Require(child.MainWindowHandle != 0 && child.MainWindowHandle == Keyless.App.Native.InputTarget.GetForegroundWindow(),
                        "Only stream into our test window");
                    var job = shell.BeginAsync(true);
                    await speech.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
                    await WaitCaption("明天下午");
                    speech.Revise!("明天上午");
                    await WaitCaption("明天上午");
                    speech.Revise("明天上午开会");
                    await WaitCaption("明天上午开会");
                    Require(!job.IsCompleted, "No live update before stop");
                    await child.StandardInput.WriteLineAsync("CHECK");
                    await child.StandardInput.FlushAsync();
                    await Signal("CHECKED");
                    shell.End(scenario == "cancel");
                    await job.WaitAsync(TimeSpan.FromSeconds(6));
                    await child.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(8));
                    Require(child.ExitCode == 0 && shell.Editor.Text == (scenario == "switch" ? Phrase : ""),
                        $"Stream outcome {scenario}: exit={child.ExitCode}, editor='{shell.Editor.Text}'");
                    Console.WriteLine($"Stream {scenario} passed.");
                }
                finally { if (!child.HasExited) child.Kill(); shell.Close(); }
            }
        }
        finally { root.Delete(true); }
    }

    private static async Task Recipient(string expected, string? scenario = null)
    {
        var box = new TextBox { Text = "前后", AcceptsReturn = true };
        var other = new TextBox { Text = "另一栏" };
        var host = new Window { Title = "Keyless test recipient", Content = new StackPanel { Children = { box, other } }, Width = 330, Height = 120 };
        host.Show();
        host.Activate();
        box.Focus();
        box.CaretIndex = 1;
        await Task.Delay(250);
        Require(host.IsActive && box.IsKeyboardFocused, "Test recipient could not acquire focus");
        Console.WriteLine("READY");
        if (scenario != null)
        {
            // Keep the child WPF UI thread pumping WM_GETOBJECT for UIA while waiting on stdin!
            var cmd = await Task.Run(Console.In.ReadLine).WaitAsync(TimeSpan.FromSeconds(8));
            Require(cmd == "CHECK", $"Unexpected stream command: {cmd}");
            // D03: External input box MUST remain untouched while live captions appear in the floating capsule!
            Require(box.Text == "前后", $"External box mutated before stop: '{box.Text}'");
            if (scenario == "switch")
            {
                other.Focus();
                await Task.Delay(120);
            }
            Console.WriteLine("CHECKED");
            if (scenario is "cancel" or "switch") expected = "";
        }
        for (int i = 0; i < 240 && box.Text != "前" + expected + "后"; i++) await Task.Delay(50);
        Require(box.Text == "前" + expected + "后",
            $"External text did not arrive at the original caret. Length {box.Text.Length}, caret {box.CaretIndex}, expected phrase present {box.Text.Contains(expected)}, focused {box.IsKeyboardFocused}, actual='{box.Text}' [{string.Join(" ", box.Text.Select(c => $"U+{(int)c:X4}"))}].");
        await Task.Delay(scenario is "cancel" or "switch" ? 600 : 200);
        Require(box.Text == "前" + expected + "后" && other.Text == "另一栏", "Duplicate or misdirected delivery");
        host.Close();
    }

    private static async Task CheckPushToTalk()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var speech = new SyntheticSpeech { Source = "语音输入。" };
            int captures = 0;
            var shell = new CloudWindow(root.FullName, true, () => { captures++; return new TestCapture(); }, speech)
            {
                InputTrace = message => Console.WriteLine("PTT trace " + message)
            };
            Application.Current.MainWindow = shell;
            shell.Show();
            shell.Activate();
            await Task.Delay(250);
            Require(shell.IsActive && shell.HoldHint.IsVisible && Keyless.App.Native.InputTarget.IsOwnWindow(),
                "No simulated hold outside the test app");
            await ControlChecks.Hold(0xA3, 1, 550);
            for (int i = 0; i < 40 && !shell.Result.IsVisible; i++) await Task.Delay(50);
            Require(captures == 1 && shell.Result.IsVisible && shell.Editor.Text == speech.Source,
                "Right Ctrl did not deliver exactly one preview to the app");
            Require(root.EnumerateFiles().All(file => file.Name is "dictation-days.json" or "history-v2.dat"), "Unexpected local recording or connection");
            Console.WriteLine("Right Ctrl to app preview passed with synthetic audio and transcript.");
            speech.Source = "明天检查github。";
            Require(new Writing([], true).ApplyDictionary(speech.Source) == Phrase, "Fixture does not match the dictionary");
            using var child = Process.Start(new ProcessStartInfo(Environment.ProcessPath!, "--recipient")
            {
                UseShellExecute = false, RedirectStandardOutput = true, CreateNoWindow = true
            })!;
            try
            {
                Require(await child.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(10)) == "READY",
                    "No target ready");
                child.Refresh();
                Require(child.MainWindowHandle != 0 && child.MainWindowHandle == Keyless.App.Native.InputTarget.GetForegroundWindow(),
                    "No simulated hold outside the dedicated recipient");
                await ControlChecks.Hold(0xA3, 1, 850);
                Console.WriteLine($"External check: captures={captures}, ASR starts={speech.Calls}, status={shell.Notice.Text}.");
                await child.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(16));
                Require(child.ExitCode == 0 && captures == 2 && shell.Editor.Text == "语音输入。",
                    $"Unexpected external delivery or retention. Captures {captures}, childExit={child.ExitCode}, editor={shell.Editor.Text}. {shell.Notice.Text}");
                Require(root.EnumerateFiles().All(file => file.Name is "dictation-days.json" or "history-v2.dat"), "External dictation wrote an unexpected file");
                Console.WriteLine("Right Ctrl to external caret passed with fake audio and service.");
            }
            finally { if (!child.HasExited) child.Kill(); }
            if (Environment.GetEnvironmentVariable("GITHUB_ACTIONS") == "true")
            {
                Application.Current.MainWindow = shell;
                shell.Activate();
                speech.Source = "让吉米尼检查anti gravity。";
                string outcome = "";
                shell.InputTrace = message =>
                {
                    Console.WriteLine("Edge trace " + message);
                    if (message.StartsWith("outcome=", StringComparison.Ordinal)) outcome = message;
                };
                // Fresh profiles exercise the first accessibility request, not just a warm browser.
                var cases = Enumerable.Repeat(ChromiumCheck.Editor.Rich, 10)
                    .Concat([ChromiumCheck.Editor.Nested, ChromiumCheck.Editor.Plain, ChromiumCheck.Editor.Switch]);
                foreach (var editor in cases)
                {
                    int before = speech.Calls;
                    outcome = "";
                    Console.WriteLine($"Edge cold start {before - 1} ({editor})");
                    await ChromiumCheck.Run(root.FullName, editor,
                        () => $"Starts={speech.Calls}, draft={shell.Editor.Text.Length}, {outcome}",
                        () => outcome.Length > 0);
                    Require(speech.Calls == before + 1, "Browser dictation started more than once");
                    if (editor == ChromiumCheck.Editor.Switch)
                        Require(outcome.StartsWith("outcome=FocusChanged", StringComparison.Ordinal)
                            && shell.Editor.Text == "让 Gemini 检查 Antigravity。", "Real focus switch did not preserve draft");
                    else Require(outcome.StartsWith("outcome=Inserted", StringComparison.Ordinal), "Missing insertion");
                }
            }
        }
        finally { root.Delete(true); }
    }

    private static async Task CheckAsync(string output, CodexQuota? live = null)
    {
        Directory.CreateDirectory(output);
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var store = new ConnectionStore(Path.Combine(root.FullName, "qwen.dat"));
            var legacy = Path.Combine(root.FullName, "api.dat");
            File.WriteAllText(legacy, "ignored-legacy-fixture");
            int checks = 0;
            bool reject = true;
            var start = new CloudWindow(root.FullName, false,
                input: () => throw new InvalidOperationException("Microphone opened in setup"),
                verify: (api, _) =>
                {
                    checks++;
                    Require(api.Workspace == "ws-test" && !api.ShareWords, "Unexpected workspace or dictionary upload");
                    return reject ? Task.FromException(new OnlineSpeechException("模拟验证失败")) : Task.CompletedTask;
                });
            Show(start);
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            async Task ShotSettings(CloudWindow view, string name)
            {
                await Task.Delay(270);
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                view.UpdateLayout();
                Require(view.SettingsContent.IsVisible && !view.MainContent.IsVisible && !view.MainNav.IsVisible &&
                    view.NavSettings.IsChecked == true && view.SettingsLabel.IsVisible &&
                    Math.Abs(view.WorkspaceSwitch.ActualWidth - 30) < 2 &&
                    Math.Abs(view.PersonalSwitch.ActualWidth - 30) < 2 &&
                    view.NavSettings.ActualWidth > 78 && view.OwnedWindows.Count == 0, "Inline settings layout: " + name);
                Shot(view, output, name);
            }

            // First run opens directly into Dictate main view with a model setup action and Moon icon (Light theme)
            Require(start.Home.IsVisible && !start.Result.IsVisible && start.StatusBadge.IsVisible && start.StatusBadgeText.Text == "选择识别模型" &&
                start.Options.MoonIcon.Visibility == Visibility.Visible && start.Options.SunIcon.Visibility != Visibility.Visible, "First launch did not open Dictate with unconnected badge");
            Shot(start, output, "01-first-launch-light");

            // Navigate to Settings for Qwen verification tests
            start.ShowSetup();
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Require(start.SettingsPane.IsVisible && start.Models.QwenEditorPanel.IsVisible, "Settings Qwen editor not open");
            await ShotSettings(start, "02-settings-unconnected");

            await start.VerifyAndSaveAsync();
            start.Models.SpeechKey.Password = "synthetic-key";
            start.Models.Workspace.Text = "invalid.example";
            await start.VerifyAndSaveAsync();
            Require(checks == 0 && start.Models.Warning.IsVisible && store.Read() == null, "Invalid configuration submitted");
            start.Models.Workspace.Text = "ws-test";
            await start.VerifyAndSaveAsync();
            Require(checks == 1 && start.Models.Warning.Text.Contains("失败") &&
                store.Read() == null, "Failed verification persisted credentials");
            reject = false;
            await start.VerifyAndSaveAsync();
            Require(checks == 2 && start.Home.IsVisible && !start.StatusBadge.IsVisible && start.Models.SpeechKey.Password.Length == 0,
                "Successful verification did not arm the app");
            Require(store.Read()?.SpeechKey == "synthetic-key", "DPAPI did not round trip");
            Require(!System.Text.Encoding.UTF8.GetString(File.ReadAllBytes(Path.Combine(root.FullName, "qwen.dat"))).Contains("synthetic-key"), "Unprotected key");
            Require(File.ReadAllText(legacy) == "ignored-legacy-fixture", "Legacy credentials changed");
            start.ShowSetup();
            start.Models.Workspace.Text = "other";
            await start.VerifyAndSaveAsync();
            Require(checks == 2 && store.Read()?.Workspace == "ws-test" && start.Models.Warning.IsVisible, "Reused key across workspaces");
            start.Close();

            bool denySeed = true;
            var connected = new CloudWindow(root.FullName, false, verifySeed: (_, _) =>
                denySeed ? Task.FromException(new OnlineSpeechException("语音密钥无效")) : Task.CompletedTask);
            Show(connected);
            Require(connected.Home.IsVisible && !connected.StatusBadge.IsVisible, "Saved credentials not loaded");
            Shot(connected, output, "03-ready-light");
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            await CheckReadingScale(connected);
            void ResizeSidebar(double change)
            {
                var thumb = connected.SidebarGrip;
                thumb.RaiseEvent(new DragStartedEventArgs(0, 0) { RoutedEvent = Thumb.DragStartedEvent });
                thumb.RaiseEvent(new DragDeltaEventArgs(change, 0) { RoutedEvent = Thumb.DragDeltaEvent });
                thumb.RaiseEvent(new DragCompletedEventArgs(change, 0, false) { RoutedEvent = Thumb.DragCompletedEvent });
                connected.UpdateLayout();
            }
            ResizeSidebar(800);
            Require(Math.Abs(connected.Sidebar.ActualWidth - Math.Clamp(connected.ActualWidth - 588, 172, 300)) < 2, "Sidebar upper bound");
            ResizeSidebar(-800);
            Require(connected.Sidebar.ActualWidth == 56 && !connected.SidebarTitle.IsVisible && connected.PersonalSwitch.IsVisible && connected.WorkspaceSwitch.IsVisible && !connected.WorkspaceLabel.IsVisible &&
                connected.NavSettings.IsVisible && connected.SidebarGrip.IsVisible, "Minimum must snap to icons");
            Shot(connected, output, "16-compact");
            ResizeSidebar(156);
            Require(new PreferencesStore(Path.Combine(root.FullName, "settings.json")).Load(out _).SidebarWidth == 212,
                "Preferred sidebar width was not saved");
            connected.NavStats.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Shot(connected, output, "12-stats-empty");
            Require(connected.StatsPane.IsVisible && connected.StatsPane.Empty.IsVisible, $"Stats must start empty {connected.StatsPane.Visibility} {connected.StatsPane.Empty.Visibility} {connected.StatsPane.Message.Text}");
            var today = DateOnly.FromDateTime(DateTime.Now);
            var statsFile = Path.Combine(root.FullName, "dictation-days.json");
            var days = new Dictionary<DateOnly, DictationDay>();
            var random = new Random(42);
            for (int i = 0; i < 365; i++)
            {
                if (i > 5 && (i == 6 || random.Next(100) < 27)) continue;
                int chars = random.Next(60, 1950);
                days[today.AddDays(-i)] = new(chars, chars * random.Next(260, 430), 1 + chars / 80);
            }
            File.WriteAllBytes(statsFile, System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(days));
            connected.SelectPage("Stats");
            var stats = connected.StatsPane;
            Require(stats.Bars.Children.Count == 30 && stats.Calendar.LastSlot - stats.Calendar.FirstSlot == 364 && stats.Calendar.LastSlot < ActivityMap.Weeks * 7, "Stats chart layout");
            await Task.Delay(245);
            Shot(connected, output, "13-stats-light");
            stats.ByTime.IsChecked = true;
            stats.ByTime.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Require(stats.TrendTitle.Text.Contains("时长") && stats.Maximum.Text.EndsWith("分钟"), "Duration metric");
            stats.ByCount.IsChecked = true;
            stats.ByCount.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Require(stats.TrendTitle.Text.Contains("次数") && stats.Maximum.Text.EndsWith("次"), "Session metric");
            stats.ByWords.IsChecked = true;
            stats.ByWords.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            void Click(ButtonBase button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            connected.SelectPage("Dictate");
            Click(connected.PoolAsr);
            Click(connected.SeedButton);
            Require(connected.Models.DoubaoSection.IsVisible, "Seed setup unavailable");
            await ShotSettings(connected, "22-seed");
            connected.Models.SeedKey.Password = "synthetic-seed";
            Click(connected.Models.SeedSave);
            Require(connected.Models.SeedWarning.IsVisible && connected.SeedState.IsChecked != true &&
                connected.QwenState.IsChecked == true, "Rejected key replaced the active speech model");
            denySeed = false;
            Click(connected.Models.SeedSave);
            Require(!connected.Models.SeedWarning.IsVisible && connected.SeedState.IsChecked == true && connected.ArkState.IsChecked != true, "Independent ASR setup");
            connected.Models.ModelText.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Require(connected.TabModel.IsChecked == true && connected.Models.ArkFields.IsVisible && !connected.Models.SeedFields.IsVisible, "Model selector");
            await ShotSettings(connected, "27-edit");
            connected.Models.ArkKey.Password = "synthetic-ark";
            Click(connected.Models.SeedSave);
            Require(connected.SeedState.IsChecked == true && connected.ArkState.IsChecked == true, "Seed priorities");
            connected.OpenSettings("Usage");
            Require(connected.SeedBrief.Text == "待授权" && connected.GptBar.Visibility == Visibility.Collapsed, "Invented usage");
            var sample = new CodexQuota(new(300, 42, null), new(10080, 81, null), DateTimeOffset.UtcNow);
            connected.DisplaySnapshot(sample, new(VolcBilling.CurrentPeriod, 1.3m, 3m, 2, DateTimeOffset.UtcNow));
            Require(connected.GptBar.Value == 42 && connected.Costs.SecondaryBar.Value == 81 &&
                connected.SeedBrief.Text.Contains("4.30"), "Usage meters failed");
            connected.HideSettings();
            connected.UpdateLayout();
            var blue = connected.FindResource("StatsAccent");
            Require(new[] { connected.GptBar, connected.WeekBar, connected.Costs.PrimaryBar, connected.Costs.SecondaryBar }
                .All(bar => bar.Foreground.ToString() == blue.ToString()), "Light usage meters must match statistics");
            Require(connected.Heat.ActiveDays > 0 && connected.Heat.Foreground.ToString() == blue.ToString(),
                "Light activity grid must match statistics");
            Require(connected.SpendCard.ActualHeight <= 90 && connected.GptBar.ActualWidth > 0 &&
                Math.Abs(connected.GptBar.ActualWidth - connected.WeekBar.ActualWidth) <= 1, "Compact quota columns");
            void CheckSidebarAlignment()
            {
                connected.UpdateLayout();
                Rect Bounds(FrameworkElement element) => element.TransformToAncestor(connected.WindowBody)
                    .TransformBounds(new Rect(element.RenderSize));
                void Aligned(double a, double b, string name) =>
                    Require(Math.Abs(a - b) <= 1, $"{name} at {connected.Sidebar.ActualWidth}: {a} vs {b}");
                Aligned(Bounds(connected.HeatCard).Left, Bounds(connected.SpendCard).Left, "Card start");
                Aligned(Bounds(connected.HeatCard).Right, Bounds(connected.SpendCard).Right, "Card end");
                Aligned(Bounds(connected.QuotaName).Left, Bounds(connected.BillName).Left, "Provider names");
                Aligned(Bounds(connected.PoolAsrIcon).Top, Bounds(connected.PoolTextIcon).Top, "Model icons");
                Aligned(Bounds(connected.PoolAsrName).Top, Bounds(connected.PoolTextName).Top, "Model names");
                Aligned(Bounds(connected.GptBar).Top, Bounds(connected.WeekBar).Top, "Meter top");
                Aligned(Bounds(connected.GptBar).Right, Bounds(connected.GptNumber).Right, "Primary value");
                Aligned(Bounds(connected.WeekBar).Right, Bounds(connected.WeekNumber).Right, "Weekly value");
                Aligned(Bounds(connected.WeekBar).Right, Bounds(connected.SeedBrief).Right, "Monthly amount");
            }
            CheckSidebarAlignment();
            await Task.Delay(240);
            Require(connected.Week.IsVisible && connected.Week.ActualHeight > 60, "Updated graph hidden after returning from settings");
            Shot(connected, output, "32-light-quota");
            connected.Width = 1920;
            connected.Height = 1032;
            await Task.Delay(280);
            Shot(connected, output, "67-full");
            connected.Width = 1080;
            connected.Height = 720;
            await Task.Delay(250);
            Require(connected.Week.IsVisible && connected.WeekDetail.Text.Length > 0, "Weekly activity is empty");
            Click(connected.SwitchActivity);
            connected.UpdateLayout();
            Require(connected.ActivityRows.IsVisible && connected.ActivityRows.Children.Count == 5 && connected.Activity.IsVisible &&
                connected.RailModels.IsVisible, "Missing daily aggregates or provider list");
            await Task.Delay(200);
            Shot(connected, output, "70-recent-days");
            Click(connected.SwitchActivity);
            connected.RailEdit.IsChecked = true;
            await Task.Delay(160);
            Shot(connected, output, "60-edit-rail");
            connected.ApplyTheme(AppTheme.Dark);
            await Task.Delay(240);
            Shot(connected, output, "66-dark");
            connected.ApplyTheme(AppTheme.Light);
            Click(connected.FindPage);
            connected.PageQuery.Text = "deepseek";
            await Task.Delay(220);
            Require(connected.Finder.IsVisible && connected.CommandRows.Children.Count == 1, "Page search not filtered");
            Shot(connected, output, "61-search");
            Click((Button)connected.CommandRows.Children[0]);
            Require(!connected.Finder.IsVisible && connected.Models.DeepPane.IsVisible, "Quick navigation did not open DeepSeek");
            connected.RailAsr.IsChecked = true;
            connected.OpenSettings("Privacy");
            await ShotSettings(connected, "62-privacy");
            connected.OpenSettings("Input");
            await ShotSettings(connected, "63-writing");
            Require(connected.Options.WrittenExample.Text.Length > 0 && connected.Options.WrittenExample.Text != connected.Options.SpokenExample.Text, "Missing punctuation preview");
            Click(connected.Options.SettingLong);
            Require(connected.Options.WrittenExample.Text.Contains("\n\n"), "Structured sample should split topics");
            await ShotSettings(connected, "69-long");
            Click(connected.Options.SettingSmart);
            connected.Options.PreviewList.IsChecked = true;
            Click(connected.Options.PreviewList);
            Require(connected.Options.WrittenExample.Text.Contains('\n'), "Missing list preview");
            connected.Options.PreviewTopic.IsChecked = true;
            Click(connected.Options.PreviewTopic);
            connected.OpenSettings("Device");
            await ShotSettings(connected, "64-mic");
            connected.HideSettings();
            connected.NavLexicon.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Task.Delay(260);
            Require(connected.Library.MemoryFriend.Fill == connected.HomeFriend.Fill && connected.Library.MemoryFriend.Fill != null,
                "Memory page must show the active character");
            Shot(connected, output, "65-memory");
            connected.SelectPage("Dictate");
            connected.OpenSettings("Offline");
            await ShotSettings(connected, "44-offline");
            Require(connected.Models.OfflinePane.IsVisible && connected.Models.OfflineGet.IsVisible && !connected.Models.DeepPane.IsVisible, "Missing offline install");
            connected.OpenSettings("Deep");
            await ShotSettings(connected, "44-deep");
            Require(connected.Models.DeepPane.IsVisible && connected.Models.DeepKey.IsVisible && !connected.Models.OfflinePane.IsVisible, "Missing DeepSeek setup");
            connected.SettingsBack.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Require(connected.Models.OfflinePane.IsVisible && connected.GoNext.IsEnabled, "Toolbar back");
            connected.GoNext.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Require(connected.Models.DeepPane.IsVisible && !connected.GoNext.IsEnabled, "Toolbar forward");
            connected.HideSettings();
            await Task.Delay(220);
            var card = new Border { Background = new VisualBrush(connected.SpendCard) };
            card.Measure(connected.SpendCard.RenderSize);
            card.Arrange(new Rect(connected.SpendCard.RenderSize));
            ShotElement(card, output, "34-quota-detail", 3);
            async Task SwitchTo(RadioButton target)
            {
                Click(target);
                await Task.Delay(280);
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                connected.UpdateLayout();
                Require(target.IsChecked == true && target.IsVisible, "Space selection");
            }
            void CheckPills(bool personal, bool compact = false)
            {
                var chosen = personal ? connected.PersonalSwitch : connected.WorkspaceSwitch;
                var other = personal ? connected.WorkspaceSwitch : connected.PersonalSwitch;
                Require(Math.Abs(other.ActualWidth - 30) <= 1 && Math.Abs(other.ActualHeight - 30) <= 1 &&
                    (compact ? Math.Abs(chosen.ActualWidth - 30) <= 1 : chosen.ActualWidth >= 80),
                    $"Dock proportions {chosen.ActualWidth} / {other.ActualWidth}");
                Require(connected.PersonalNav.IsVisible == personal && connected.PersonalPane.IsVisible == personal &&
                    connected.WorkspaceNav.IsVisible != personal && connected.NavSettings.IsVisible, "Space navigation");
            }
            CheckPills(false);
            connected.Editor.Text = "未完成的文稿";
            await SwitchTo(connected.PersonalSwitch);
            CheckPills(true);
            Require(connected.Overview.PersonalTrend.Counts.Length == 30 &&
                connected.Overview.PersonalWords.Text == days.Where(d => d.Key > today.AddDays(-30)).Sum(d => d.Value.Characters).ToString("N0"), "Personal summary");
            Require(connected.Heat.Counts.SequenceEqual(connected.Overview.PersonalTrend.Counts) &&
                Enumerable.Range(0, 30).All(i => connected.Heat.Counts[i] == days.GetValueOrDefault(today.AddDays(i - 29)).Characters) &&
                connected.Overview.PersonalWords.Text == connected.TotalWords.Text,
                "Sidebar and personal activity must use the same 30 days");
            Shot(connected, output, "36-personal");
            Require(connected.Overview.MonthGrid.Children.Count == 42 && connected.Overview.DayWords.Text == $"{days[today].Characters:N0} 字", "Daily details");
            var dateCells = connected.Overview.MonthGrid.Children.Cast<RadioButton>().ToArray();
            var firstDay = dateCells.First(b => b.IsVisible && b.IsEnabled);
            Click(firstDay);
            Require(firstDay.IsChecked == true && connected.Overview.DayWords.Text == $"{days.GetValueOrDefault((DateOnly)firstDay.Tag).Characters:N0} 字",
                "Selected day did not update details");
            Click(connected.Overview.BrowseMonth0Button);
            Click(connected.Overview.PrevMonth);
            Require(dateCells.SequenceEqual(connected.Overview.MonthGrid.Children.Cast<RadioButton>()) &&
                connected.Overview.NextMonth.IsEnabled && dateCells.Count(b => b.IsChecked == true) == 1, "Month navigation");
            Click(connected.Overview.NextMonth);
            Require(!connected.Overview.NextMonth.IsEnabled, "Future month must be disabled");
            Click(connected.SidebarButton);
            connected.UpdateLayout();
            CheckPills(true, true);
            Shot(connected, output, "37-personal-rail");
            await SwitchTo(connected.WorkspaceSwitch);
            CheckPills(false, true);
            Click(connected.SidebarButton);
            connected.UpdateLayout();
            Require(connected.Editor.Text == "未完成的文稿" && connected.DictatePane.IsVisible, "Switch lost draft");
            connected.Editor.Clear();
            connected.SelectPage("Stats");
            Shot(connected, output, "33-light-stats");
            connected.SelectPage("Dictate");
            ResizeSidebar(-38);
            CheckSidebarAlignment();
            CheckPills(false);
            Click(connected.PersonalSwitch);
            Click(connected.WorkspaceSwitch);
            await SwitchTo(connected.PersonalSwitch);
            CheckPills(true);
            await SwitchTo(connected.WorkspaceSwitch);
            CheckPills(false);
            var halfWidth = connected.GptBar.ActualWidth;
            Require(halfWidth >= 58 && connected.GptLabel.ActualWidth >= 28, "Narrow quota columns");
            connected.DisplaySnapshot(sample with { Secondary = null }, null);
            connected.UpdateLayout();
            Require(!connected.WeekLine.IsVisible && connected.GptBar.ActualWidth >= 2 * halfWidth, "Single quota must span card");
            ResizeSidebar(38);
            connected.DisplaySnapshot(live ?? sample, null);
            await Task.Delay(100);
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            connected.OpenSettings("Usage");
            await ShotSettings(connected, "23-usage");
            connected.HideSettings();
            Require(connected.BrandMark.Source is BitmapSource { PixelWidth: >= 128 }, "Low resolution sidebar icon");
            Require(connected.Icon is BitmapFrame { Decoder: { } icon } &&
                icon.Frames.Select(f => f.PixelWidth).Order().SequenceEqual(new[] { 16,20,24,32,40,48,64,128,256 }),
                "Incomplete Windows icon");
            var iconSample = new Grid { Background = new SolidColorBrush(Color.FromRgb(236,237,241)) };
            iconSample.Children.Add(new System.Windows.Controls.Image
            {
                Source = connected.BrandMark.Source, Width = 256, Height = 256,
                Effect = new System.Windows.Media.Effects.DropShadowEffect
                    { Direction = 270, ShadowDepth = 7, BlurRadius = 15, Opacity = .22, Color = Color.FromRgb(65,75,98) }
            });
            iconSample.Measure(new Size(346,346));
            iconSample.Arrange(new Rect(0,0,346,346));
            ShotElement(iconSample, output, "49-keyless-icon", 1);
            Shot(connected, output, "24-home");
            connected.OpenSettings("Appearance");
            Require(connected.Options.Day.IsChecked == true && connected.Options.Warm.IsVisible, "Neutral light is the default");
            await ShotSettings(connected, "29-appearance");
            var themeStore = new PreferencesStore(Path.Combine(root.FullName, "settings.json"));
            var neutral = connected.Sidebar.Background.ToString();
            Click(connected.Options.Warm);
            Require(themeStore.Load(out _).Theme == AppTheme.Warm && connected.Sidebar.Background.ToString() != neutral,
                "Warm theme was not saved and applied");
            await ShotSettings(connected, "30-warm-settings");
            connected.HideSettings();
            Shot(connected, output, "31-warm");
            connected.OpenSettings("Appearance");
            Click(connected.Options.ThemeButton);
            Require(connected.Options.Night.IsChecked == true, "Night shortcut from warm");
            Click(connected.Options.ThemeButton);
            Require(connected.Options.Warm.IsChecked == true, "Return to warm after night");
            Click(connected.Options.Night);
            Click(connected.Options.Day);
            Require(themeStore.Load(out _).Theme == AppTheme.Light && connected.Sidebar.Background.ToString() == neutral,
                "Switching from warm through dark did not restore light");
            connected.HideSettings();
            connected.PoolText.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Require(connected.EditPool.IsVisible && !connected.SpeechPool.IsVisible, "Editing quick switch");
            Shot(connected, output, "26-editor-pool");
            connected.PoolAsr.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Require(!connected.EditPool.IsVisible && connected.SpeechPool.IsVisible, "Recognition quick switch");
            Click(connected.QwenButton);
            Require(connected.QwenState.IsChecked == true, "Qwen switch failed");
            // Never let the setup fixture route subsequent synthetic text to an external service.
            var providerFile = Path.Combine(root.FullName, "providers.dat");
            Require(!System.Text.Encoding.UTF8.GetString(File.ReadAllBytes(providerFile)).Contains("synthetic-ark"), "Key stored in plaintext");
            File.Delete(providerFile);
            connected.SelectPage("Stats");
            connected.NavSettings.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Require(connected.SettingsNav.IsVisible && connected.TopNav.IsVisible && connected.Options.InputSection.IsVisible &&
                Window.GetWindow(connected.SettingsContent) == connected && !connected.StatsPane.IsVisible, "Inline settings navigation");
            Require(connected.NavSettings.IsChecked == true && connected.SettingsLabel.IsVisible &&
                connected.WindowBody.IsEnabled && connected.WindowBody.Effect == null, "Settings space not selected");
            await ShotSettings(connected, "18-settings-inline");
            Click(connected.SidebarButton);
            connected.UpdateLayout();
            Require(connected.SettingsContent.IsVisible && !connected.SettingsLabel.IsVisible &&
                connected.NavSettings.ActualWidth == 30 && connected.TabInput.IsVisible, "Compact settings rail");
            Click(connected.SidebarButton);
            connected.UpdateLayout();
            connected.ApplyTheme(AppTheme.Dark);
            await ShotSettings(connected, "21-settings-dark");
            connected.ApplyTheme(AppTheme.Light);
            connected.SettingsSearch.Text = "头像";
            Require(connected.TabProfile.IsVisible && !connected.TabInput.IsVisible && !connected.NoSettings.IsVisible,
                "Profile is missing from settings search");
            connected.SettingsSearch.Text = "F8";
            Require(!connected.TabInput.IsVisible && connected.TabDevice.IsVisible, "Settings search failed");
            connected.TabDevice.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Require(connected.DeviceSection.IsVisible && !connected.Options.InputSection.IsVisible, "Settings panel switch");
            connected.SettingsSearch.Clear();
            connected.OpenSettings("Profile");
            connected.ProfileEditor.ProfileName.Text = "青禾";
            Require(connected.ProfileEditor.EditAvatar.Fill is ImageBrush, "Avatar load failed");
            connected.ProfileEditor.SaveProfile.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Require(connected.Overview.MainName.Text == "青禾" && connected.MainAvatar.Fill is ImageBrush, "Profile did not update");
            var reopen = new CloudWindow(root.FullName, false);
            Show(reopen);
            Require(reopen.Overview.MainName.Text == "青禾" && reopen.MainAvatar.Fill is ImageBrush, "Profile did not persist");
            reopen.Close();
            connected.SettingsBack.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await SwitchTo(connected.PersonalSwitch);
            connected.Overview.ProfileShortcut.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Require(connected.ProfileSection.IsVisible && connected.ProfileEditor.EditAvatar.IsVisible, "Profile shortcut");
            Require(connected.ProfileEditor.FriendChoices.Children.Count == 8, "Companions missing");
            Click((Button)((Border)connected.ProfileEditor.FriendChoices.Children[2]).Child);
            Require(connected.ProfileEditor.WearChoices.Children.Count == 3 && connected.ProfileEditor.StickerGallery.Children.Count == Companions.Accessories.Length, "Missing stickers");
            void Pick(int index) => Click((Button)((Border)connected.ProfileEditor.StickerGallery.Children[index]).Child);
            Button Slot(int index) => (Button)connected.ProfileEditor.WearChoices.Children[index];
            Pick(0);
            Click(connected.ProfileEditor.PreviousSticker);
            Require((int)Slot(1).Tag == Companions.Accessories.Length - 1, "Previous sticker didn't wrap");
            Click(connected.ProfileEditor.NextSticker);
            Require((int)Slot(1).Tag == 0, "Next sticker didn't wrap");
            var outfits = new UniformGrid { Columns = 8, Background = Brushes.White };
            for (int wear = 0; wear < Companions.Accessories.Length; wear++)
            {
                Pick(wear);
                Require((int)Slot(1).Tag == wear, "Incorrect centered sticker");
                Require(connected.ProfileEditor.EditAvatar.Fill == Companions.Art(3, wear), "Accessory preview mismatch");
                for (int friend = 1; friend <= Companions.Names.Length; friend++)
                    outfits.Children.Add(new System.Windows.Shapes.Rectangle { Fill = Companions.Art(friend, wear), Margin = new Thickness(3) });
            }
            int sheetHeight = 150 * Companions.Accessories.Length;
            outfits.Measure(new Size(1200, sheetHeight));
            outfits.Arrange(new Rect(0,0,1200,sheetHeight));
            ShotElement(outfits, output, "41-outfits", 1);
            var extras = new UniformGrid { Columns = 8, Background = Brushes.White };
            for (int wear = 14; wear < Companions.Accessories.Length; wear++)
                for (int friend = 1; friend <= Companions.Names.Length; friend++)
                    extras.Children.Add(new System.Windows.Shapes.Rectangle { Fill = Companions.Art(friend,wear), Margin = new Thickness(4) });
            var extraSize = new Size(1200, 150 * (Companions.Accessories.Length - 14));
            extras.Measure(extraSize);
            extras.Arrange(new Rect(extraSize));
            ShotElement(extras, output, "50-sticker-fits", 1);
            Pick(15);
            await ShotSettings(connected, "51-hardhat");
            ShotElement(connected.ProfileEditor.DressingRoom, output, "52-helmet-detail", 2);
            Click(connected.ProfileEditor.StickerGalleryToggle);
            await ShotSettings(connected, "53-gallery");
            Require(connected.ProfileEditor.StickerGallery.IsVisible && connected.ProfileEditor.StickerGallery.Children.Count == Companions.Accessories.Length, "Gallery missing");
            Click((Button)((Border)connected.ProfileEditor.StickerGallery.Children[17]).Child);
            Require(connected.ProfileEditor.StickerGallery.IsVisible && connected.ProfileEditor.EditAvatar.Fill == Companions.Art(3,17), "Puppy selection");
            Click(connected.ProfileEditor.StickerGalleryToggle);
            await ShotSettings(connected, "54-puppy");
            ShotElement(connected.ProfileEditor.DressingRoom, output, "55-dog-detail", 2);
            Click(connected.ProfileEditor.StickerGalleryToggle);
            await ShotSettings(connected, "56-stickers");
            ShotElement(connected.ProfileEditor.DressingRoom, output, "57-sticker-sheet", 2);
            Click(connected.ProfileEditor.StickerGalleryToggle);
            var details = new UniformGrid { Columns = 3, Background = Brushes.White };
            foreach (var (friend, wear) in new[] { (3, 9), (2, 3), (1, 6) })
                details.Children.Add(new System.Windows.Shapes.Rectangle { Fill = Companions.Art(friend, wear) });
            details.Measure(new Size(900, 300));
            details.Arrange(new Rect(0, 0, 900, 300));
            ShotElement(details, output, "43-details", 1);
            Pick(1);
            await ShotSettings(connected, "17-profile");
            Pick(6);
            await ShotSettings(connected, "42-cat");
            Click(connected.ProfileEditor.RemoveSticker);
            Require((int)Slot(1).Tag == 0, "Failed to remove sticker");
            Pick(3);
            await ShotSettings(connected, "44-flower");
            ShotElement(connected.ProfileEditor.DressingRoom, output, "45-flower-detail", 2);
            Pick(8);
            Click(Slot(2));
            Require(connected.ProfileEditor.WearName.Text == "小黄鸭", "Side sticker did not advance");
            await ShotSettings(connected, "46-duck");
            ShotElement(connected.ProfileEditor.DressingRoom, output, "47-duck-detail", 2);
            connected.ApplyTheme(AppTheme.Dark);
            await ShotSettings(connected, "48-duck-dark");
            connected.ApplyTheme(AppTheme.Light);
            var pepper = Slot(2);
            pepper.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, Environment.TickCount) { RoutedEvent = Mouse.MouseEnterEvent });
            Require(connected.ProfileEditor.EditAvatar.Fill == Companions.Art(3, 10) && connected.HomeFriend.Fill != connected.ProfileEditor.EditAvatar.Fill,
                "Hover should only update the preview");
            pepper.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, Environment.TickCount) { RoutedEvent = Mouse.MouseLeaveEvent });
            Require(connected.ProfileEditor.EditAvatar.Fill == Companions.Art(3, 9), "Leaving the sticker should restore the selection");
            Click(connected.ProfileEditor.SaveProfile);
            Require(connected.HomeFriend.Fill == Companions.Art(3, 9) &&
                connected.MainAvatar.Fill == connected.HomeFriend.Fill, "Home avatar accessory missing");
            var savedFriend = new CloudWindow(root.FullName, false);
            Require(savedFriend.HomeFriend.Fill == Companions.Art(3, 9), "Wear choice not persisted");
            savedFriend.Close();
            await SwitchTo(connected.PersonalSwitch);
            CheckPills(true);
            Require(connected.PersonalPane.IsVisible && connected.SettingsSearch.Text.Length == 0, "Profile did not return home");
            Shot(connected, output, "38-personal-profile");
            await SwitchTo(connected.WorkspaceSwitch);
            Require(connected.StatsPane.IsVisible, "Space switch did not restore statistics");
            Require(connected.WindowBody.Effect == null && !connected.SettingsNav.IsVisible &&
                connected.WindowBody.IsEnabled, "Settings backdrop not restored");
            stats.Week.IsChecked = true;
            stats.Week.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Require(stats.Bars.Children.Count == 7 && stats.Characters.Text == days.Values.Take(6).Sum(d => d.Characters).ToString("N0"), "Weekly total");
            connected.SidebarButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            connected.ApplyTheme(AppTheme.Dark);
            Shot(connected, output, "14-stats-compact-dark");
            Require(Math.Abs(connected.Sidebar.ActualWidth - 56) < 2 && connected.NavSettings.IsVisible &&
                connected.SidebarTitle.Visibility == Visibility.Collapsed, "Compact navigation");
            connected.SidebarButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            connected.ApplyTheme(AppTheme.Light);
            stats.Quarter.IsChecked = true;
            stats.Quarter.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Require(stats.Characters.Text == days.Where(p => p.Key > today.AddDays(-90)).Sum(p => p.Value.Characters).ToString("N0"), "Quarter total");
            connected.OpenSettings("Input");
            connected.Width = 800;
            connected.Height = 520;
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            void CheckInputRows()
            {
                var rows = new[] { connected.Options.DirectMode, connected.Options.PasteMode, connected.Options.CommandMode, connected.Options.StartWithNote,
                    connected.Options.CleanOption, connected.Options.GroupOption, connected.Options.SplitOption };
                var tracks = rows.Select(row => (Border)row.Template.FindName("Track", row)).ToArray();
                var positions = tracks.Select(track => track.TranslatePoint(default, connected.SettingsContent).X);
                Require(rows.All(row => row.ActualHeight == rows[0].ActualHeight && row.ActualWidth == rows[0].ActualWidth)
                    && positions.Max() - positions.Min() <= 1, "Input row or switch alignment");
            }
            connected.HideSettings();
            connected.SelectPage("Dictate");
            await Task.Delay(250);
            Shot(connected, output, "44-narrow");
            connected.SelectPage("Personal");
            await Task.Delay(250);
            Shot(connected, output, "68-calendar-small");
            connected.SelectPage("Stats");
            connected.OpenSettings("Input");
            await ShotSettings(connected, "19-settings-small");
            CheckInputRows();
            Require(connected.SettingsPane.ScrollableWidth == 0 && connected.SettingsPane.ScrollableHeight == 0 &&
                connected.SettingsBack.IsVisible, "Small settings overflow");
            Click(connected.Options.CompactPreview);
            Require(connected.Options.WritingPreview.IsVisible, "Compact sample toggle");
            Click(connected.Options.CompactPreview);
            connected.OpenSettings("Ark");
            await ShotSettings(connected, "28-model-small");
            Require(connected.SettingsPane.ScrollableWidth == 0 && connected.Models.ArkFields.IsVisible, "Small model picker overflow");
            connected.Models.ChooseArk.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Require(!connected.Models.ArkFields.IsVisible, "Cannot collapse credentials");
            connected.OpenSettings("Usage");
            Click(connected.Costs.BillingToggle);
            Require(connected.Costs.BillingForm.IsVisible, "Missing billing authorization form");
            connected.Costs.BillingSecret.Password = "discard-test";
            connected.OpenSettings("Device");
            Require(connected.Costs.BillingSecret.Password.Length == 0, "Authorization text retained");
            await ShotSettings(connected, "20-device-small");
            connected.AudioOptions.Devices.IsDropDownOpen = true;
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Require(connected.AudioOptions.Devices.Template.FindName("PART_Popup", connected.AudioOptions.Devices) is Popup { IsOpen: true } &&
                connected.AudioOptions.Devices.SelectedItem != null, "Microphone dropdown");
            connected.AudioOptions.Devices.IsDropDownOpen = false;
            await SwitchTo(connected.WorkspaceSwitch);
            Require(!connected.SettingsContent.IsVisible && connected.WindowBody.IsEnabled, "Workspace did not replace settings");
            Shot(connected, output, "15-stats-small");
            Require(stats.Scroll.ScrollableHeight > 0 && stats.Scroll.ScrollableWidth == 0, "Small window stats scroll");
            connected.Width = 1080;
            connected.Height = 720;
            File.Delete(statsFile);
            connected.NavDictate.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);

            // Native resize and WPF's SizeChanged-driven second layout can land in separate frames.
            bool FitsDraft()
            {
                var pane = connected.DictatePane;
                var draft = connected.Composer;
                return pane.IsVisible && pane.ActualWidth > 700 && pane.ActualHeight > 580 &&
                    Math.Abs(draft.ActualWidth - pane.ActualWidth) < 2 &&
                    Math.Abs(draft.ActualHeight - Math.Round(pane.ActualHeight * .355)) < 2;
            }
            for (int attempt = 0; attempt < 40 && !FitsDraft(); attempt++)
            {
                await Task.Delay(50);
                connected.UpdateLayout();
            }
            Require(FitsDraft(), $"Unexpected desktop composer proportions: {connected.Composer.RenderSize} in {connected.DictatePane.RenderSize}");
            Require(connected.HomeFriend.ActualHeight >= 128 && connected.Mic.ActualHeight > connected.HomeFriend.ActualHeight && connected.HomeTitle.IsVisible && connected.DailyCount.IsVisible, "Pet is clipped");
            connected.Editor.Text = "待确认的手稿";
            connected.ExpandBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            connected.UpdateLayout();
            Require(!connected.Home.IsVisible && connected.Composer.ActualHeight > 420 && connected.Copy.IsVisible,
                "Expanded composer did not expose the editable draft");
            connected.ExpandBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Require(connected.Home.IsVisible && connected.Editor.Text == "待确认的手稿", "Collapsing lost the draft");
            connected.Clear.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Require(connected.Editor.Text.Length == 0 && !connected.Result.IsVisible, "Draft was not cleared");
            connected.NavBook.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Require(connected.Library.LexBookView.IsVisible && !connected.Library.LexChatView.IsVisible, "Dictionary navigation failed");
            connected.NavLexicon.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Require(connected.Library.LexChatView.IsVisible && !connected.Library.LexBookView.IsVisible, "Memory navigation failed");
            connected.SelectPage("Dictate");

            // Verify Light <-> Dark theme toggle swaps Moon -> Sun icon and persists
            connected.Options.ThemeButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Require(connected.Options.MoonIcon.Visibility != Visibility.Visible && connected.Options.SunIcon.Visibility == Visibility.Visible, "Theme toggle did not switch to Sun icon in Dark mode");
            Shot(connected, output, "04-ready-dark");
            connected.Options.ThemeButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Require(connected.Options.MoonIcon.Visibility == Visibility.Visible && connected.Options.SunIcon.Visibility != Visibility.Visible, "Theme toggle did not switch back to Moon icon in Light mode");

            var saved = new PreferencesStore(Path.Combine(root.FullName, "settings.json"));
            connected.FormatMode.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Require(saved.Load(out _).Mode == DictationMode.Structured, "Offline mode selection did not persist");

            // Verify dedicated Capsule page (placed after Lexicon, before Settings) + White/Black & 01/02/06/08 persistence
            connected.SelectPage("Capsule");
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            connected.Capsules.CapFriend.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Task.Delay(420);
            Require(connected.Capsules.PreviewFriend.IsVisible && saved.Load(out _).Capsule == CapsuleStyle.Companion,"Companion not saved");
            await ShotSettings(connected, "25-companion");
            connected.Capsules.CapStyle01Btn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Require(connected.CapsulePane.IsVisible && saved.Load(out _).CapsuleTone == CapsuleColor.White &&
                saved.Load(out _).Capsule == CapsuleStyle.Porcelain01, "Capsule defaults are not White + Porcelain01");
            await ShotSettings(connected, "05-capsule-white-01");
            connected.Capsules.CapStyle02Btn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            connected.Capsules.CapColorBlackBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Require(saved.Load(out _).Capsule == CapsuleStyle.Ribbon02 && saved.Load(out _).CapsuleTone == CapsuleColor.Black, "Capsule choices did not persist");
            await ShotSettings(connected, "06-capsule-black-02");
            connected.Capsules.CapStyle01Btn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            connected.Capsules.CapColorWhiteBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

            // Verify Settings page (Light & Dark) + Compact OpenAI-Icon Model Dropdown + Account Sub-Page
            connected.SelectPage("Settings");
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            await ShotSettings(connected, "07a-settings-overview");
            CheckInputRows();
            connected.OpenSettings("Input");
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Require(connected.Options.DirectMode.IsVisible && connected.Options.DirectMode.IsChecked == true, "Settings controls missing");
            Require(!connected.Models.QwenStateText.IsVisible && connected.Models.QwenStateText.Text.Length == 0, "Connected Qwen should hide redundant status text");
            await ShotSettings(connected, "07-settings-light");
            connected.Options.CleanOption.IsChecked = false;
            connected.Options.CleanOption.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            connected.OpenSettings("Device");
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Require(connected.AudioOptions.Devices.IsVisible && connected.AudioOptions.Devices.Items.Count > 0, "No system default microphone option");
            connected.AudioOptions.Bind1.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var configured = saved.Load(out _);
            Require(configured.CloudKey == DictationKey.F8 && !configured.SimplifySpeech && connected.TriggerName.Text == "F8",
                "Device settings or disabled rule not preserved");
            connected.AudioOptions.Bind0.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            connected.Options.CleanOption.IsChecked = true;
            connected.Options.CleanOption.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            connected.OpenSettings("Plan");
            connected.PreviewModelDropdown(["gpt-5.4", "gpt-5.4-mini", "gpt-4.1"], "gpt-5.4");
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Require(!connected.Models.PlanStateLabel.IsVisible, "Connected ChatGPT should hide redundant status text");
            await ShotSettings(connected, "07e-settings-connected-light");
            connected.Models.ModelDropdownToggle.IsChecked = true;
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Require(connected.Models.ModelDropdownItems.Children.Count == 3 && (string)connected.Models.ModelDropdownToggle.Tag == "gpt-5.4",
                "Designer model dropdown did not populate");
            ShotElement(connected.Models.ModelDropdownCard, output, "07c-model-dropdown-light");
            connected.CloseModelDropdown();

            // Verify clicking "账户" navigates to dedicated ChatGPT Account Sub-Page (Light & Dark)
            var sampleAcc1 = new PlanAccount
            {
                ClientId = "client_h55BW6", Subject = "sub-1", Email = "demo@outlook.com",
                Access = "tok", Scopes = "chatgpt.tokens.use.direct", Model = "gpt-5.4"
            };
            var sampleAcc2 = new PlanAccount
            {
                ClientId = "client_98KLP2", Subject = "sub-2", Email = "work@studio.dev",
                Access = "tok2", Scopes = "chatgpt.tokens.use.direct", Model = "gpt-4.1"
            };
            connected.Models.PlanAccountBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Require(connected.PlanAccountPane.IsVisible && !connected.SettingsPane.IsVisible, "Account button did not open PlanAccountPane");
            connected.PreviewAccountPage([sampleAcc1, sampleAcc2], sampleAcc1);
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            await ShotSettings(connected, "07g-account-page-light");
            connected.Options.ThemeButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            connected.PreviewAccountPage([sampleAcc1, sampleAcc2], sampleAcc1);
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            await ShotSettings(connected, "07h-account-page-dark");
            connected.SelectPage("Settings");
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            await ShotSettings(connected, "07b-settings-dark");
            connected.OpenSettings("Plan");
            connected.PreviewModelDropdown(["gpt-5.4", "gpt-5.4-mini", "gpt-4.1"], "gpt-5.4");
            connected.Models.ModelDropdownToggle.IsChecked = true;
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            ShotElement(connected.Models.ModelDropdownCard, output, "07d-model-dropdown-dark");
            connected.CloseModelDropdown();
            connected.Options.ThemeButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            connected.HideSettings();
            Require(connected.Home.IsVisible && !connected.SettingsPane.IsVisible, "Did not return to Dictate");
            connected.Close();
            store.Write(null);
            Require(store.Read() == null, "Disconnect did not clear credentials");

            var blocked = new CloudWindow(root.FullName, false, verify: (_, ct) => Task.Delay(Timeout.Infinite, ct));
            Show(blocked);
            blocked.ShowSetup();
            blocked.Models.Workspace.Text = "ws-test";
            blocked.Models.SpeechKey.Password = "synthetic-key";
            var verification = blocked.VerifyAndSaveAsync();
            Require(!blocked.Models.Submit.IsEnabled, "Duplicate verification allowed");
            blocked.Close();
            await verification.WaitAsync(TimeSpan.FromSeconds(2));
            Require(store.Read() == null, "Closed dialog wrote credentials");

            // Capture real OverlayWindow screenshots across 01/02/06/08 (silent & speaking, white & black)
            var overlay = new OverlayWindow();
            overlay.ApplyAppearance(CapsuleStyle.Companion, CapsuleColor.White);
            overlay.Begin();
            overlay.Left = overlay.Top = -20000;
            for (int i=1;i<=8;i++)
            {
                overlay.Friend.Fill = Companions.Art(i,0);
                for (int k=0;k<16;k++) overlay.UpdateLevel(.77f,"00:02");
                Shot(overlay, output, $"friend-{i}");
            }
            foreach (var (style, tag) in new[] { (CapsuleStyle.Porcelain01, "01"), (CapsuleStyle.Ribbon02, "02"), (CapsuleStyle.Frosted06, "06"), (CapsuleStyle.Slim08, "08") })
            {
                overlay.ApplyAppearance(style, CapsuleColor.White);
                overlay.Begin();
                overlay.Left = overlay.Top = -20000;
                overlay.UpdateLayout();
                Shot(overlay, output, $"overlay-{tag}-white-silent");
                for (int k = 0; k < 14; k++) overlay.UpdateLevel(0.68f, "00:02");
                Shot(overlay, output, $"overlay-{tag}-white-active");
            }
            overlay.ApplyAppearance(CapsuleStyle.Ribbon02, CapsuleColor.Black);
            overlay.Begin();
            for (int k = 0; k < 14; k++) overlay.UpdateLevel(0.68f, "00:02");
            Shot(overlay, output, "overlay-02-black-active");
            overlay.Close();

            var prefs = new PreferencesStore(Path.Combine(root.FullName, "settings.json"));
            var words = new WordRule[] { new("无建", "无键"), new("百练", "百炼") };
            prefs.Save(new Preferences { Words = words, Style = WritingStyle.Verbatim });
            File.WriteAllText(prefs.LibraryPath, "ignored-history-fixture");

            await CheckEarlyAudio(Directory.CreateDirectory(Path.Combine(root.FullName, "capture-check")).FullName);
            await CheckSlowMicrophone(root.FullName);
            var speech = new SyntheticSpeech { Source = "无建支持中英文输入。" };
            TestCapture? microphone = null;
            var window = new CloudWindow(root.FullName, false, () => microphone = new TestCapture(), speech);
            Show(window);

            Require(window.Library.LexiconList.Items.Count == 0, "Hidden book built rows during startup");
            // Exercise unified Lexicon page (对话训练 + 词库记忆 + inline hotword) + in-app dictation into ChatInput
            window.SelectPage("Lexicon");
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            window.Library.ChatInput.Text = "听成了吉米妮";
            await window.SendLexiconChatAsync();
            window.Library.ChatInput.Text = "Gemini";
            await window.SendLexiconChatAsync();
            Require(window.Library.LocalDecision.IsVisible, "Local teaching proposal missing");
            Shot(window, output, "08-lexicon-chat");
            window.Library.LocalConfirmBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Require(!window.Library.LocalDecision.IsVisible && prefs.Load(out _).Words.Length == 3, "Local teaching did not save");

            // Verify in-app dictation writes directly into focused ChatInput at the caret (Bug #8)
            window.Library.ChatInput.Text = "请记住：";
            window.Library.ChatInput.CaretIndex = window.Library.ChatInput.Text.Length;
            speech.Source = "无建支持中英文输入。";
            var inApp = window.BeginAsync(true, forceInApp: window.Library.ChatInput);
            await WaitForCapture(window);
            await Task.Delay(160);
            Require(window.Library.ChatInput.Text == "请记住：明天下午", "Chat did not stream at the caret");
            window.End(false);
            await inApp.WaitAsync(TimeSpan.FromSeconds(5));
            Require(window.LexiconPane.IsVisible && window.Library.ChatInput.Text == "请记住：无键支持中英文输入。",
                $"In-app dictation did not insert into ChatInput: page={window.LexiconPane.IsVisible}, text={window.Library.ChatInput.Text}");
            window.Library.ChatInput.Clear();

            window.SetLexiconSub("Book");
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            await Task.Delay(240);
            Shot(window, output, "09-lexicon-book");
            window.Library.BookQuery.Text = "gEMINi";
            Require(window.Library.LexiconList.Items.Count == 1, "Case-insensitive dictionary search");
            window.Library.BookQuery.Text = "not found";
            Require(window.Library.NoWords.IsVisible, "No results hint");
            window.Library.BookQuery.Clear();
            Require(window.Library.LexiconList.Items.Count == 3, "Book did not pick up the newly confirmed word");
            var row = window.Library.LexiconList.Items[0];
            window.SetLexiconSub("Chat");
            window.SetLexiconSub("Book");
            Require(ReferenceEquals(row, window.Library.LexiconList.Items[0]), "Unchanged book rebuilt rows");
            window.ApplyTheme(AppTheme.Dark);
            window.UpdateLayout();
            Require(ReferenceEquals(row, window.Library.LexiconList.Items[0]) &&
                window.Library.LexiconList.ItemContainerGenerator.ContainerFromIndex(0) is ListBoxItem item &&
                item.Template.FindName("Row", item) is Border themed &&
                Equals(themed.BorderBrush, window.FindResource("BorderBrush")), "Dictionary theme did not update in place");
            window.ApplyTheme(AppTheme.Light);
            window.SelectPage("Dictate");

            var recording = window.BeginAsync(false);
            await speech.Started.Task.WaitAsync(TimeSpan.FromSeconds(3));
            Require(window.IsVisible && window.TrialBar.IsVisible && !window.RecordingCapsuleVisible && !window.TopNav.IsEnabled, "Trial must stay in the workspace");
            await Task.Delay(240);
            Require(window.Editor.Text == "明天下午" && !window.ShortcutHint.IsVisible, "In-window preview missing");
            Shot(window, output, "10-listening-light");
            await WaitForCapture(window);
            window.TrialStop.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await recording.WaitAsync(TimeSpan.FromSeconds(5));
            Require(window.Result.IsVisible && window.Editor.Text == "无键支持中英文输入。", "User dictionary lost");
            Require(microphone?.Disposed == true, "Capture leaked");

            speech.Source = "让吉米妮检查anti gravity。";
            var learned = window.BeginAsync(false);
            await WaitForCapture(window);
            window.End(false);
            await learned.WaitAsync(TimeSpan.FromSeconds(5));
            Require(window.Editor.Text == "让 Gemini 检查 Antigravity。", "A new window did not use learned preferences");
            speech.Source = "用 codex 看一下 github 上的 api 文档。";
            var example = window.BeginAsync(false);
            await WaitForCapture(window);
            window.End(false);
            await example.WaitAsync(TimeSpan.FromSeconds(5));
            Require(window.Editor.Text.Contains("GitHub") && window.Editor.Text.Contains("Codex"), "Missing technical terms");
            Shot(window, output, "11-result-light");
            speech.Source = "今天有三件事，第一，修复输入问题，第二，优化设置页面，第三，更新使用说明。";
            var automatic = window.BeginAsync(false);
            await WaitForCapture(window);
            window.End(false);
            await automatic.WaitAsync(TimeSpan.FromSeconds(5));
            Require(window.Editor.Text.Contains("\n2. 优化设置页面"), "Automatic grouping not applied");
            window.Editor.Text = "保留手改";
            var cancelled = window.BeginAsync(false);
            await WaitForCapture(window);
            await Task.Delay(160);
            Require(window.Editor.Text == "明天下午", "Previous draft hid live text");
            window.End(true);
            await cancelled.WaitAsync(TimeSpan.FromSeconds(5));
            Require(window.Editor.Text == "保留手改" && microphone?.Disposed == true, "Cancellation lost last draft");

            speech.Fail = true;
            var error = window.BeginAsync(false);
            await WaitForCapture(window);
            await Task.Delay(160);
            window.End(false);
            await error.WaitAsync(TimeSpan.FromSeconds(5));
            Require(window.Editor.Text == "保留手改" && window.Notice.Text.Contains("失败") &&
                File.ReadAllText(prefs.LibraryPath) == "ignored-history-fixture",
                "Failure changed draft or history");
            var captured = new DictationStatsStore(statsFile).Load(DateOnly.FromDateTime(DateTime.Now));
            Require(captured?.Total(7).Sessions == 5, "Only successful dictations count");
            window.Options.StatsOption.IsChecked = false;
            window.Options.StatsOption.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            speech.Fail = false;
            var disabled = window.BeginAsync(false);
            await WaitForCapture(window);
            window.End(false);
            await disabled.WaitAsync(TimeSpan.FromSeconds(5));
            Require(new DictationStatsStore(statsFile).Load(DateOnly.FromDateTime(DateTime.Now))?.Total(7).Sessions == 5,
                "Statistics opt-out failed");
            window.Close();

            var path = Path.Combine(root.FullName, "notes.dat");
            var encrypted = new ProtectedStore<PersonalNote[]>(path);
            var ai = new PersonalAI(new SamplePlan(), new MemoryBook([], encrypted.Save));
            var smart = new CloudWindow(root.FullName, false, () => new TestCapture(),
                new SyntheticSpeech { Source = "稍后在检查一次。" }) { Assistant = ai };
            Show(smart);
            var correction = smart.BeginAsync(false);
            await WaitForCapture(smart);
            smart.End(false);
            await correction.WaitAsync(TimeSpan.FromSeconds(5));
            Require(smart.Editor.Text == "稍后再检查一次。", "Smart correction was not applied");
            await smart.EditAsync(EditTask.Format);
            Require(smart.Editor.Text.Contains("检查结果"), "Format preview did not update");
            ai.Memory.Remember([new("专名", "Example", "Example")]);
            smart.SelectPage("Lexicon");
            smart.SetLexiconSub("Book");
            Require(smart.Library.LexiconList.Items.Count == 4, "Missing personal memory");
            smart.SelectPage("Settings");
            smart.Assistant = null;
            Require(smart.Library.LexiconList.Items.Count == 3 && !smart.LexiconPane.IsVisible && smart.SettingsContent.IsVisible, "Account switch left stale rows in the hidden library");
            smart.SelectPage("Lexicon");
            Require(smart.Library.LexiconList.Items.Count == 3 && smart.LexiconPane.IsVisible, "Wrong local words after switching account");
            smart.Close();
            Console.WriteLine("Desktop composer, shortcuts, rule persistence, inline trial, floating shortcut dictation, profile and settings space, Light/Warm/Dark themes, 4-style White/Black capsules, Designer model dropdown, Lexicon and AI editing checks passed.");
        }
        finally { root.Delete(true); }
    }

    private static void Show(Window window)
    {
        window.ShowActivated = false;
        window.ShowInTaskbar = false;
        window.WindowStartupLocation = WindowStartupLocation.Manual;
        window.Left = window.Top = -20000;
        window.Show();
        window.UpdateLayout();
    }

    private sealed class EarlyInput : IAudioInput
    {
        private readonly PcmQueue _queue = new();
        public bool Started { get; private set; }
        public bool Disposed { get; private set; }
        public bool CaptureEnded { get; private set; }
        public float Level => .3f;
        public long LastFrameTicks => Environment.TickCount64;
        public void Start() { _queue.Push([0, 64, 0, 32]); Started = true; }
        public void Stop() { CaptureEnded = true; _queue.Complete(); }
        public void Dispose() { _queue.DiscardPending(); Disposed = true; }
        public IAsyncEnumerable<float[]> Read(CancellationToken ct) => _queue.Read(ct);
    }

    private sealed class LateReader : ISpeechApi
    {
        internal int Calls;
        internal bool Intact;
        public async Task<string> TranscribeAsync(IAsyncEnumerable<float[]> frames, Preferences prefs,
            WritingStyle style, Action<string> preview, CancellationToken ct)
        {
            Calls++;
            await Task.Delay(1050, ct);
            await foreach (var frame in frames.WithCancellation(ct))
                Intact = frame.SequenceEqual(new[] { .5f, .25f });
            return "开头保留。";
        }
    }

    private static async Task CheckEarlyAudio(string root)
    {
        var speech = new LateReader();
        var window = new CloudWindow(root, false, () => throw new InvalidOperationException("Unexpected cold open"), speech);
        Show(window);
        try
        {
            foreach (bool chord in new[] { true, false })
            {
                var mic = new EarlyInput();
                window.PrepareCapture(() => mic);
                for (int i=0; i<100 && !window.DevicePrepared; i++) await Task.Delay(10);
                Require(window.DevicePrepared && !mic.Started, "Initialization must not start recording");
                window.StartPending();
                await Task.Delay(RightControlGesture.HoldMilliseconds);
                Require(mic.Started && speech.Calls == 0, "No uploads before the hold is confirmed");
                if (chord)
                {
                    window.CancelPending();
                    for (int i=0; i<100 && !mic.Disposed; i++) await Task.Delay(10);
                    Require(mic.Disposed && speech.Calls == 0, "Chord did not discard pending audio");
                    continue;
                }
                var pending = window.BeginAsync(true, forceInApp: window.Editor);
                await WaitForCapture(window);
                window.End(false);
                await pending.WaitAsync(TimeSpan.FromSeconds(4));
                Require(speech.Intact && speech.Calls == 1, "Lost leading samples while waiting for provider");
                Console.WriteLine("First PCM samples retained across hold and 1050ms provider delay, chord discarded.");
            }
        }
        finally { window.Close(); }
    }

    private static async Task CheckSlowMicrophone(string root)
    {
        using var gate = new ManualResetEventSlim();
        var driverStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var speech = new SyntheticSpeech { Source = "连续听写。" };
        var capture = new TestCapture();
        var window = new CloudWindow(root, false, () =>
        {
            driverStarted.TrySetResult();
            if (!gate.Wait(TimeSpan.FromSeconds(4))) throw new TimeoutException();
            return capture;
        }, speech);
        Show(window);
        try
        {
            var watch = Stopwatch.StartNew();
            var pending = window.BeginAsync(true, forceInApp: window.Editor);
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Require(window.IsVisible && window.RecordingCapsuleVisible && !window.CaptureReady, "Capsule blocked behind driver");
            Console.WriteLine($"Capsule visible after {watch.ElapsedMilliseconds} ms from BeginAsync, before blocked microphone");
            await driverStarted.Task.WaitAsync(TimeSpan.FromSeconds(2));
            await Task.Delay(1200);
            window.End(false);
            await pending.WaitAsync(TimeSpan.FromSeconds(1));
            gate.Set();
            for (int i = 0; i < 100 && !capture.Disposed; i++) await Task.Delay(10);
            Require(capture.Disposed && speech.Calls == 0 && window.IsVisible, "Late start leaked audio or hid the workspace");
        }
        finally { gate.Set(); window.Close(); }

        var continuous = new CloudWindow(root, false, () => new TestCapture(), speech);
        Show(continuous);
        try
        {
            var pending = continuous.BeginAsync(false, continuous: true, forceInApp: continuous.Editor);
            await WaitForCapture(continuous);
            Require(continuous.IsVisible && continuous.RecordingCapsuleVisible &&
                continuous.RecordingOverlay!.Meter.IsVisible && !continuous.RecordingOverlay.Notice.IsVisible, "Continuous shortcut hid the workspace");
            continuous.End(true);
            await pending.WaitAsync(TimeSpan.FromSeconds(2));
            Require(continuous.IsVisible && !continuous.RecordingCapsuleVisible, "Continuous stop lost the workspace");
        }
        finally { continuous.Close(); }
    }

    private static async Task WaitForCapture(CloudWindow window)
    {
        for (int i = 0; i < 150 && !window.CaptureReady; i++) await Task.Delay(10);
        Require(window.CaptureReady, "Audio did not start");
    }

    private static async Task CheckReadingScale(CloudWindow window)
    {
        // Include ancestor transforms: FontSize alone won't detect a scaled container.
        static double Em(FrameworkElement text, double size)
        {
            var root = (Visual)Window.GetWindow(text)!.Content;
            return text.TransformToAncestor(root).TransformBounds(new Rect(0, 0, size, size)).Height;
        }
        var original = window.RenderSize;
        window.OpenSettings("Input");
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        var settingsWidth = window.SettingsContent.ActualWidth;
        double[] Measure() =>
        [
            Em(window.NavDictate, window.NavDictate.FontSize),
            Em(window.DraftHint, window.DraftHint.FontSize),
            Em(window.SettingsHeading, window.SettingsHeading.FontSize),
            Em(window.Options.DirectMode, window.Options.DirectMode.FontSize)
        ];
        var baseline = Measure();
        foreach (var size in new[] { new Size(1920, 1032), new Size(800, 520), original })
        {
            window.Width = size.Width;
            window.Height = size.Height;
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            // Hosted Windows desktops may constrain the requested size to their virtual display.
            window.UpdateLayout();
            var actual = window.RenderSize;
            var expectedSidebar = Math.Clamp(Math.Round(actual.Width * 212 / 1080), 180, 212);
            Require(Math.Abs(window.Sidebar.ActualWidth - expectedSidebar) < 2,
                $"Sidebar {window.Sidebar.ActualWidth}, expected {expectedSidebar} at {actual} (requested {size})");
            Require(Measure().SequenceEqual(baseline), $"Text scale changed at {size}");
            if (actual.Width >= 1080 && actual.Height >= 720 && original.Width >= 1080 && original.Height >= 720 || actual == original)
                Require(Math.Abs(window.SettingsContent.ActualWidth - settingsWidth) < 2, $"Settings width changed at {size}");
        }
        window.HideSettings();
    }

    private static void Shot(Window window, string path, string name)
    {
        window.UpdateLayout();
        ShotElement((FrameworkElement)window.Content, path, name);
    }

    private static void ShotElement(FrameworkElement visual, string path, string name, int? captureScale = null)
    {
        visual.UpdateLayout();
        int scale = captureScale ?? (Environment.GetEnvironmentVariable("KEYLESS_PROBE_1X") == "1" ? 1 : 2);
        int w = Math.Max(1, (int)Math.Ceiling(visual.ActualWidth * scale));
        int h = Math.Max(1, (int)Math.Ceiling(visual.ActualHeight * scale));
        var image = new RenderTargetBitmap(w, h, 96 * scale, 96 * scale, PixelFormats.Pbgra32);
        image.Render(visual);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(image));
        using var file = File.Create(Path.Combine(path, name + ".png"));
        encoder.Save(file);
        Console.WriteLine("Captured " + name);
    }

    private sealed class SamplePlan : IPlanText
    {
        public Task<string> AskAsync(string instructions, string content, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            if (instructions.Contains("memories"))
                return Task.FromResult("""
                    {"reply":"聊到开发时，我会保留这些工具的英文写法。微信里，你更喜欢直接说重点。","memories":[
                      {"kind":"专名","name":"Gemini","value":"Gemini","scope":"全部"},
                      {"kind":"专名","name":"Antigravity","value":"Antigravity","scope":"全部"},
                      {"kind":"风格","name":"微信","value":"简短直接","scope":"聊天"}]}
                    """);
            return Task.FromResult(instructions.Contains("一个话题一段") ? "稍后复核检查结果。" : "稍后再检查一次。");
        }
    }

    private sealed class SyntheticSpeech : ISpeechApi
    {
        internal TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal volatile Action<string>? Revise;
        internal string Source = "";
        internal bool Fail;
        internal int Calls;
        public async Task<string> TranscribeAsync(IAsyncEnumerable<float[]> frames, Preferences preferences,
            WritingStyle style, Action<string> preview, CancellationToken token)
        {
            Interlocked.Increment(ref Calls);
            Require(preferences.Words.Length == 0 && preferences.SharedNames.Length == 0 && style == WritingStyle.Natural, "Legacy style or vocabulary sent");
            await foreach (var frame in frames.WithCancellation(token))
            {
                Started.TrySetResult();
                Revise = preview;
                preview("明天下午");
            }
            if (Fail) throw new OnlineSpeechException("识别失败");
            return Source;
        }
    }

    private sealed class TestCapture : IAudioInput
    {
        private readonly TaskCompletionSource _stop = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public float Level => .8f;
        public long LastFrameTicks => Environment.TickCount64;
        public bool CaptureEnded => _stop.Task.IsCompleted;
        public bool Disposed { get; private set; }
        public void Start() { }
        public void Stop() => _stop.TrySetResult();
        public void Dispose() { Stop(); Disposed = true; }
        public async IAsyncEnumerable<float[]> Read([EnumeratorCancellation] CancellationToken token)
        {
            yield return [.01f, .04f];
            await _stop.Task.WaitAsync(token);
        }
    }
}
