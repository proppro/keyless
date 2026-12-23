using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Keyless.App;
using Keyless.App.Audio;
using Keyless.Core;

namespace Keyless.Probe;

internal static class UiChecks
{
    [STAThread]
    public static int Main(string[] args)
    {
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
                if (args is ["--recipient"]) await Recipient(Phrase);
                else if (args is ["--recipient-list"]) await Recipient(ListPhrase);
                else if (args is ["--multiline"]) await MultilineDelivery();
                else if (args is ["--delivery"])
                {
                    await AdaptiveChecks.Exercise();
                    await MultilineDelivery();
                }
                else if (args is ["--idle"]) await MeasureIdle();
                else if (args is ["--ptt"]) await CheckPushToTalk();
                else if (args is ["--input"])
                {
                    await ControlChecks.RunAsync();
                    await InputChecks.Exercise(false);
                    await AdaptiveChecks.Exercise();
                    await MultilineDelivery();
                    await CheckPushToTalk();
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

    private static async Task Recipient(string expected)
    {
        var box = new TextBox { Text = "前后", AcceptsReturn = true };
        var host = new Window { Title = "Keyless test recipient", Content = box, Width = 330, Height = 120 };
        host.Show();
        host.Activate();
        box.Focus();
        box.CaretIndex = 1;
        await Task.Delay(250);
        Require(host.IsActive && box.IsKeyboardFocused, "Test recipient could not acquire focus");
        Console.WriteLine("READY");
        for (int i = 0; i < 240 && box.Text != "前" + expected + "后"; i++) await Task.Delay(50);
        Require(box.Text == "前" + expected + "后",
            $"External text did not arrive at the original caret. Length {box.Text.Length}, caret {box.CaretIndex}, expected phrase present {box.Text.Contains(expected)}, focused {box.IsKeyboardFocused}.");
        await Task.Delay(200);
        Require(box.Text == "前" + expected + "后", "Duplicate delivery");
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
            Require(!root.EnumerateFiles().Any(), "Unexpected local recording, history or connection");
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
                Require(!root.EnumerateFiles().Any(), "External dictation wrote a file");
                Console.WriteLine("Right Ctrl to external caret passed with fake audio and service, no history.");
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

    private static async Task CheckAsync(string output)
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
            // First run opens directly into Dictate main view with red "未连接" status badge and Moon icon (Light theme)
            Require(start.Home.IsVisible && !start.Result.IsVisible && start.StatusBadgeText.Text == "未连接" &&
                start.MoonIcon.Visibility == Visibility.Visible && start.SunIcon.Visibility != Visibility.Visible, "First launch did not open Dictate with unconnected badge");
            Shot(start, output, "01-first-launch-light");

            // Navigate to Settings for Qwen verification tests
            start.ShowSetup();
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Require(start.SettingsPane.IsVisible && start.QwenEditorPanel.IsVisible, "Settings Qwen editor not open");
            Shot(start, output, "02-settings-unconnected");

            await start.VerifyAndSaveAsync();
            start.SpeechKey.Password = "synthetic-key";
            start.Workspace.Text = "invalid.example";
            await start.VerifyAndSaveAsync();
            Require(checks == 0 && start.Warning.IsVisible && store.Read() == null, "Invalid configuration submitted");
            start.Workspace.Text = "ws-test";
            await start.VerifyAndSaveAsync();
            Require(checks == 1 && start.Warning.Text.Contains("失败") &&
                store.Read() == null, "Failed verification persisted credentials");
            reject = false;
            await start.VerifyAndSaveAsync();
            Require(checks == 2 && start.Home.IsVisible && start.StatusBadgeText.Text != "未连接" && start.SpeechKey.Password.Length == 0,
                "Successful verification did not arm the app");
            Require(store.Read()?.SpeechKey == "synthetic-key", "DPAPI did not round trip");
            Require(!System.Text.Encoding.UTF8.GetString(File.ReadAllBytes(Path.Combine(root.FullName, "qwen.dat"))).Contains("synthetic-key"), "Unprotected key");
            Require(File.ReadAllText(legacy) == "ignored-legacy-fixture", "Legacy credentials changed");
            start.ShowSetup();
            start.Workspace.Text = "other";
            await start.VerifyAndSaveAsync();
            Require(checks == 2 && store.Read()?.Workspace == "ws-test" && start.Warning.IsVisible, "Reused key across workspaces");
            start.Close();

            var connected = new CloudWindow(root.FullName, false);
            Show(connected);
            Require(connected.Home.IsVisible && connected.StatusBadgeText.Text != "未连接", "Saved credentials not loaded");
            Shot(connected, output, "03-ready-light");

            Require(Math.Abs(connected.Composer.ActualWidth - 672) < 2 && Math.Abs(connected.Composer.ActualHeight - 96) < 2,
                "Unexpected desktop composer proportions");
            Require(connected.SilkWave.ActualHeight > 190 && connected.Mic.ActualHeight >= 200, "Voiceprint is clipped");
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
            Require(connected.LexBookView.IsVisible && !connected.LexChatView.IsVisible, "Dictionary navigation failed");
            connected.NavLexicon.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Require(connected.LexChatView.IsVisible && !connected.LexBookView.IsVisible, "Memory navigation failed");
            connected.SelectPage("Dictate");

            // Verify Light <-> Dark theme toggle swaps Moon -> Sun icon and persists
            connected.ThemeButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Require(connected.MoonIcon.Visibility != Visibility.Visible && connected.SunIcon.Visibility == Visibility.Visible, "Theme toggle did not switch to Sun icon in Dark mode");
            Shot(connected, output, "04-ready-dark");
            connected.ThemeButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Require(connected.MoonIcon.Visibility == Visibility.Visible && connected.SunIcon.Visibility != Visibility.Visible, "Theme toggle did not switch back to Moon icon in Light mode");

            var saved = new PreferencesStore(Path.Combine(root.FullName, "settings.json"));
            connected.FormatMode.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Require(saved.Load(out _).Mode == DictationMode.Structured, "Offline mode selection did not persist");

            // Verify dedicated Capsule page (placed after Lexicon, before Settings) + White/Black & 01/02/06/08 persistence
            connected.SelectPage("Capsule");
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Require(connected.CapsulePane.IsVisible && saved.Load(out _).CapsuleTone == CapsuleColor.White &&
                saved.Load(out _).Capsule == CapsuleStyle.Porcelain01, "Capsule defaults are not White + Porcelain01");
            Shot(connected, output, "05-capsule-white-01");
            connected.CapStyle02Btn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            connected.CapColorBlackBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Require(saved.Load(out _).Capsule == CapsuleStyle.Ribbon02 && saved.Load(out _).CapsuleTone == CapsuleColor.Black, "Capsule choices did not persist");
            Shot(connected, output, "06-capsule-black-02");
            connected.CapStyle01Btn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            connected.CapColorWhiteBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

            // Verify Settings page (Light & Dark) + Compact OpenAI-Icon Model Dropdown + Account Sub-Page
            connected.SelectPage("Settings");
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Shot(connected, output, "07a-settings-overview");
            connected.InputSection.IsExpanded = true;
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Require(connected.DirectMode.IsVisible && connected.DirectMode.IsChecked == true, "Settings controls missing");
            Require(!connected.QwenStateText.IsVisible && connected.QwenStateText.Text.Length == 0, "Connected Qwen should hide redundant status text");
            Shot(connected, output, "07-settings-light");
            connected.CleanOption.IsChecked = false;
            connected.CleanOption.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            connected.DeviceSection.IsExpanded = true;
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Require(connected.Devices.IsVisible && connected.Devices.Items.Count > 0, "No system default microphone option");
            connected.Bind1.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var configured = saved.Load(out _);
            Require(configured.CloudKey == DictationKey.F8 && !configured.SimplifySpeech && connected.TriggerName.Text == "F8",
                "Device settings or disabled rule not preserved");
            connected.Bind0.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            connected.CleanOption.IsChecked = true;
            connected.CleanOption.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            connected.PlanSection.IsExpanded = true;
            connected.PreviewModelDropdown(["gpt-5.4", "gpt-5.4-mini", "gpt-4.1"], "gpt-5.4");
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Require(!connected.PlanStateLabel.IsVisible, "Connected ChatGPT should hide redundant status text");
            Shot(connected, output, "07e-settings-connected-light");
            connected.ModelDropdownToggle.IsChecked = true;
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Require(connected.ModelDropdownItems.Children.Count == 3 && (string)connected.ModelDropdownToggle.Tag == "gpt-5.4",
                "Designer model dropdown did not populate");
            ShotElement(connected.ModelDropdownCard, output, "07c-model-dropdown-light");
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
            connected.PlanAccountBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Require(connected.PlanAccountPane.IsVisible && !connected.SettingsPane.IsVisible, "Account button did not open PlanAccountPane");
            connected.PreviewAccountPage([sampleAcc1, sampleAcc2], sampleAcc1);
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Shot(connected, output, "07g-account-page-light");
            connected.ThemeButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            connected.PreviewAccountPage([sampleAcc1, sampleAcc2], sampleAcc1);
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Shot(connected, output, "07h-account-page-dark");
            connected.SelectPage("Settings");
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Shot(connected, output, "07b-settings-dark");
            connected.PlanSection.IsExpanded = true;
            connected.PreviewModelDropdown(["gpt-5.4", "gpt-5.4-mini", "gpt-4.1"], "gpt-5.4");
            connected.ModelDropdownToggle.IsChecked = true;
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            ShotElement(connected.ModelDropdownCard, output, "07d-model-dropdown-dark");
            connected.CloseModelDropdown();
            connected.ThemeButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            connected.SelectPage("Dictate");
            Require(connected.Home.IsVisible && !connected.SettingsPane.IsVisible, "Did not return to Dictate");
            connected.Close();
            store.Write(null);
            Require(store.Read() == null, "Disconnect did not clear credentials");

            var blocked = new CloudWindow(root.FullName, false, verify: (_, ct) => Task.Delay(Timeout.Infinite, ct));
            Show(blocked);
            blocked.ShowSetup();
            blocked.Workspace.Text = "ws-test";
            blocked.SpeechKey.Password = "synthetic-key";
            var verification = blocked.VerifyAndSaveAsync();
            Require(!blocked.Submit.IsEnabled, "Duplicate verification allowed");
            blocked.Close();
            await verification.WaitAsync(TimeSpan.FromSeconds(2));
            Require(store.Read() == null, "Closed dialog wrote credentials");

            // Capture real OverlayWindow screenshots across 01/02/06/08 (silent & speaking, white & black)
            var overlay = new OverlayWindow();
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

            var speech = new SyntheticSpeech { Source = "无建支持中英文输入。" };
            TestCapture? microphone = null;
            var window = new CloudWindow(root.FullName, false, () => microphone = new TestCapture(), speech);
            Show(window);

            Require(window.LexiconList.Children.Count == 0, "Hidden book built rows during startup");
            // Exercise unified Lexicon page (对话训练 + 词库记忆 + inline hotword) + in-app dictation into ChatInput
            window.SelectPage("Lexicon");
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            window.ChatInput.Text = "听成了吉米妮";
            await window.SendLexiconChatAsync();
            window.ChatInput.Text = "Gemini";
            await window.SendLexiconChatAsync();
            Require(window.LocalDecision.IsVisible, "Local teaching proposal missing");
            Shot(window, output, "08-lexicon-chat");
            window.LocalConfirmBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Require(!window.LocalDecision.IsVisible && prefs.Load(out _).Words.Length == 3, "Local teaching did not save");

            // Verify in-app dictation writes directly into focused ChatInput at the caret (Bug #8)
            window.ChatInput.Text = "请记住：";
            window.ChatInput.CaretIndex = window.ChatInput.Text.Length;
            speech.Source = "无建支持中英文输入。";
            var inApp = window.BeginAsync(true, forceInApp: window.ChatInput);
            window.End(false);
            await inApp.WaitAsync(TimeSpan.FromSeconds(5));
            Require(window.LexiconPane.IsVisible && window.ChatInput.Text == "请记住：无键支持中英文输入。",
                $"In-app dictation did not insert into ChatInput: page={window.LexiconPane.IsVisible}, text={window.ChatInput.Text}");
            window.ChatInput.Clear();

            window.SetLexiconSub("Book");
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Shot(window, output, "09-lexicon-book");
            Require(window.LexiconList.Children.Count == 3, "Book did not pick up the newly confirmed word");
            var row = window.LexiconList.Children[0];
            window.SetLexiconSub("Chat");
            window.SetLexiconSub("Book");
            Require(ReferenceEquals(row, window.LexiconList.Children[0]), "Unchanged book rebuilt rows");
            window.ApplyTheme(AppTheme.Dark);
            Require(!ReferenceEquals(row, window.LexiconList.Children[0]), "Book retained old theme");
            window.ApplyTheme(AppTheme.Light);
            window.SelectPage("Dictate");

            var recording = window.BeginAsync(false);
            await speech.Started.Task.WaitAsync(TimeSpan.FromSeconds(3));
            Require(!window.IsVisible && window.RecordingCapsuleVisible && !window.TopNav.IsEnabled, "Trial must show only the recording capsule");
            await Task.Delay(240);
            Shot(window.RecordingOverlay!, output, "10-listening-light");
            window.End(false);
            await recording.WaitAsync(TimeSpan.FromSeconds(5));
            Require(window.Result.IsVisible && window.Editor.Text == "无键支持中英文输入。", "User dictionary lost");
            Require(microphone?.Disposed == true, "Capture leaked");

            speech.Source = "让吉米妮检查anti gravity。";
            var learned = window.BeginAsync(false);
            window.End(false);
            await learned.WaitAsync(TimeSpan.FromSeconds(5));
            Require(window.Editor.Text == "让 Gemini 检查 Antigravity。", "A new window did not use learned preferences");
            speech.Source = "用 codex 看一下 github 上的 api 文档。";
            var example = window.BeginAsync(false);
            window.End(false);
            await example.WaitAsync(TimeSpan.FromSeconds(5));
            Require(window.Editor.Text.Contains("GitHub") && window.Editor.Text.Contains("Codex"), "Missing technical terms");
            Shot(window, output, "11-result-light");
            speech.Source = "今天有三件事，第一，修复输入问题，第二，优化设置页面，第三，更新使用说明。";
            var automatic = window.BeginAsync(false);
            window.End(false);
            await automatic.WaitAsync(TimeSpan.FromSeconds(5));
            Require(window.Editor.Text.Contains("\n2. 优化设置页面"), "Automatic grouping not applied");
            window.Editor.Text = "保留手改";
            var cancelled = window.BeginAsync(false);
            window.End(true);
            await cancelled.WaitAsync(TimeSpan.FromSeconds(5));
            Require(window.Editor.Text == "保留手改" && microphone?.Disposed == true, "Cancellation lost last draft");

            speech.Fail = true;
            var error = window.BeginAsync(false);
            window.End(false);
            await error.WaitAsync(TimeSpan.FromSeconds(5));
            Require(window.Editor.Text == "保留手改" && window.Notice.Text.Contains("失败") &&
                File.ReadAllText(prefs.LibraryPath) == "ignored-history-fixture",
                "Failure changed draft or history");
            window.Close();

            var path = Path.Combine(root.FullName, "notes.dat");
            var encrypted = new ProtectedStore<PersonalNote[]>(path);
            var ai = new PersonalAI(new SamplePlan(), new MemoryBook([], encrypted.Save));
            var smart = new CloudWindow(root.FullName, false, () => new TestCapture(),
                new SyntheticSpeech { Source = "稍后在检查一次。" }) { Assistant = ai };
            Show(smart);
            var correction = smart.BeginAsync(false);
            smart.End(false);
            await correction.WaitAsync(TimeSpan.FromSeconds(5));
            Require(smart.Editor.Text == "稍后再检查一次。", "Smart correction was not applied");
            await smart.EditAsync(EditTask.Format);
            Require(smart.Editor.Text.Contains("检查结果"), "Format preview did not update");
            ai.Memory.Remember([new("专名", "Example", "Example")]);
            smart.SelectPage("Lexicon");
            smart.SetLexiconSub("Book");
            Require(smart.LexiconList.Children.Count == 4, "Missing personal memory");
            smart.SelectPage("Settings");
            smart.Assistant = null;
            Require(smart.LexiconList.Children.Count == 0, "Old account rows retained while hidden");
            smart.SelectPage("Lexicon");
            Require(smart.LexiconList.Children.Count == 3, "Wrong local words after switching account");
            smart.Close();
            Console.WriteLine("Desktop composer, shortcuts, rule persistence, capsule-only dictation, Light/Dark theme, 4-style White/Black capsules, Designer model dropdown, Lexicon and AI editing checks passed.");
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

    private static void Shot(Window window, string path, string name)
    {
        window.UpdateLayout();
        ShotElement((FrameworkElement)window.Content, path, name);
    }

    private static void ShotElement(FrameworkElement visual, string path, string name)
    {
        visual.UpdateLayout();
        int w = Math.Max(1, (int)Math.Ceiling(visual.ActualWidth * 2));
        int h = Math.Max(1, (int)Math.Ceiling(visual.ActualHeight * 2));
        var image = new RenderTargetBitmap(w, h, 192, 192, PixelFormats.Pbgra32);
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
            return Task.FromResult(instructions.Contains("合理分段") ? "稍后复核检查结果。" : "稍后再检查一次。");
        }
    }

    private sealed class SyntheticSpeech : ISpeechApi
    {
        internal TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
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
