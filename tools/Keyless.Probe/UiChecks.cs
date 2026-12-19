using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Keyless.App;
using Keyless.App.Audio;
using Keyless.App.Native;
using Keyless.Core;

namespace Keyless.Probe;

internal static class UiChecks
{
    public static int Run(string wav, string output) => RunWpf(() => CheckUi(wav, output));
    public static int RunInput(bool waitForFocus) => RunWpf(() => InputChecks.Exercise(waitForFocus));

    private static int RunWpf(Func<Task> run)
    {
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.Resources.MergedDictionaries.Add(new ResourceDictionary
        {
            Source = new Uri("pack://application:,,,/Keyless;component/Theme.xaml")
        });
        int result = 1;
        app.Startup += async (_, _) =>
        {
            try
            {
                await run();
                result = 0;
            }
            catch (Exception ex) { Console.Error.WriteLine(ex); }
            finally { app.Shutdown(); }
        };
        app.Run();
        return result;
    }

    private static async Task CheckUi(string wav, string output)
    {
        Directory.CreateDirectory(output);
        string settingsPath = Path.Combine(output, $"check-{Guid.NewGuid():N}.json");
        var store = new PreferencesStore(settingsPath);
        var defaults = new Preferences();
        store.Save(defaults);
        var samples = Program.ReadWave(wav);
        Replay? replay = null;
        bool fail = false;
        var window = new MainWindow(store, _ => fail
            ? throw new InvalidOperationException("录音失败，请检查麦克风连接和系统权限。")
            : replay = new Replay(samples), false);
        Offscreen(window);
        window.Show();
        window.UpdateLayout();
        Capture(window, "loading");
        Require(window.Headline.Text.Contains("准备") && window.Keycaps.Children.Count == 0, "Loading offered a shortcut");
        await window.LoadEngineAsync(Path.Combine(output, "missing-test-models"));
        Capture(window, "model-error");
        Require(window.ListenLabel.Text == "重新加载" && window.Message.Text.Contains("模型"), "Missing model is not actionable");
        await window.LoadEngineAsync();
        Require(window.StateText.Text == "离线就绪", "Local model did not load: " + window.Message.Text);
        Capture(window, "desktop");
        Capture(window, "desktop-150", 1.5);
        window.DemoCode.IsChecked = true;
        Require(window.DemoResult.Text.Contains("GitHub"), "Technical preview failed");
        window.OriginalMode.IsChecked = true;
        Require(window.DemoRaw.Text == window.DemoResult.Text, "Demo ignored mode change");
        window.DemoChat.IsChecked = true;
        window.NaturalMode.IsChecked = true;
        window.Width = window.MinWidth;
        window.Height = window.MinHeight;
        Capture(window, "compact");
        window.Width = 1000;
        window.Height = 756;
        window.UpdateLayout();
        var session = window.BeginListeningAsync(false);
        Require(replay != null && window.Listening.IsVisible, "Recording UI did not appear");
        await replay!.Ready.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Capture(window, "listening");
        var latency = Stopwatch.StartNew();
        window.EndListening(false);
        await session.WaitAsync(TimeSpan.FromSeconds(10));
        var result = window.Editor.Text;
        Require(result.Length > 0 && window.ResultPanel.IsVisible, "No recognized text: " + window.Message.Text);
        Console.WriteLine($"Stop to preview {latency.ElapsedMilliseconds} ms: {result}");
        Capture(window, "result");
        if (result.EndsWith('。'))
        {
            window.Editor.Text = result[..^1];
            await Task.Delay(500);
            Require(window.Learn.IsVisible, "Period preference was not offered");
            Capture(window, "remember");
            Press(window.Learn);
            Require(store.Load(out _).GeneralEnd == SentenceEnd.OmitPeriod, "Preference was not saved");
            Press(window.Learn);
            Require(store.Load(out _).GeneralEnd == SentenceEnd.Default, "Undo did not restore preference");
            window.Editor.Text = result;
        }
        window.ChatMode.IsChecked = true;
        Require(window.Editor.Text == result.TrimEnd('。'), "Chat mode failed");
        window.OriginalMode.IsChecked = true;
        Require(window.Editor.Text == result, "Original mode lost text");
        window.Editor.Text = "手工修改的内容。";
        window.NaturalMode.IsChecked = true;
        Require(window.Editor.Text == "手工修改的内容。", "Style change overwrote an edit");
        var cancel = window.BeginListeningAsync(false);
        window.EndListening(true);
        await cancel.WaitAsync(TimeSpan.FromSeconds(4));
        Require(window.Editor.Text == "手工修改的内容。", "Cancel lost the last result");
        window.Editor.Text = string.Concat(Enumerable.Repeat("这是中英文混合的长段落。Keyless voice input. ", 55));
        window.Width = window.MinWidth;
        window.Height = window.MinHeight;
        Capture(window, "long-result");
        fail = true;
        await window.BeginListeningAsync(false);
        Require(window.Message.Text.Contains("麦克风"), "Missing device error was not reported");
        Capture(window, "device-error");

        window.Width = 1000;
        window.Height = 756;
        Require(!File.Exists(store.LibraryPath), "History was retained without opt-in");
        window.ShowLocalDraft(window.DemoRaw.Text);
        Require(window.Editor.Text == window.DemoResult.Text && window.Compare.IsVisible, "Incorrect time repair");
        Capture(window, "correction", 1.5);

        const string source = "我们等一下讨论这个项目。";
        const string rewrite = "晚些时候聊项目。";
        window.ShowLocalDraft(source);
        window.Editor.Text = rewrite;
        var save = window.Dispatcher.InvokeAsync(() =>
        {
            var dialog = Application.Current.Windows.OfType<PhraseWindow>().Single();
            try
            {
                Require(dialog.Original.Text == source && dialog.Preferred.Text == rewrite, "Wrong correction pair");
                Capture(dialog, "remember-sentence");
                Press(dialog.SaveButton);
                Require(!dialog.IsVisible, "Memory confirmation failed");
            }
            finally { if (dialog.IsVisible) dialog.Close(); }
        }, DispatcherPriority.ApplicationIdle);
        Press(window.RememberButton);
        await save;
        var encrypted = new LibraryStore(store.LibraryPath,
            bytes => ProtectedData.Protect(bytes, null, DataProtectionScope.CurrentUser),
            bytes => ProtectedData.Unprotect(bytes, null, DataProtectionScope.CurrentUser));
        Require(encrypted.Load().Phrases.Single().Preferred == rewrite, "Cannot read back confirmed memory");
        window.ShowLocalDraft(source);
        Require(window.Editor.Text == rewrite && window.OriginalText.Text == source && window.Compare.IsVisible,
            "Missing recall or review");
        Capture(window, "recalled", 1.5);
        window.OriginalMode.IsChecked = true;
        Require(window.Editor.Text == source && !window.RememberButton.IsEnabled, "Memory affected verbatim");
        window.NaturalMode.IsChecked = true;
        Press(window.MemoryButton);
        Require(window.Records.Items.Count == 1 && window.LibraryPane.IsVisible, "Memory list empty");
        var add = window.Dispatcher.InvokeAsync(() =>
        {
            var dialog = Application.Current.Windows.OfType<PhraseWindow>().Single();
            try
            {
                dialog.Original.Text = source;
                dialog.Preferred.Text = "不能默默覆盖原来的写法。";
                Press(dialog.SaveButton);
                Require(dialog.IsVisible && dialog.Warning.Text.Length > 0, "New phrase silently replaced an existing one");
                dialog.ScenePicker.SelectedIndex = (int)Scene.Chat;
                dialog.StylePicker.SelectedIndex = 1;
                dialog.Preferred.Text = "一会儿聊项目";
                Press(dialog.SaveButton);
                Require(!dialog.IsVisible, "Cannot create a phrase with another scope");
            }
            finally { if (dialog.IsVisible) dialog.Close(); }
        }, DispatcherPriority.ApplicationIdle);
        Press(window.AddPhrase);
        await add;
        Require(window.Records.Items.Count == 2 && encrypted.Load().Phrases[0] is
            { Scene: Scene.Chat, Style: WritingStyle.Chat, Preferred: "一会儿聊项目" }, "Incorrect phrase scope");
        Capture(window, "memory", 1.5);
        Press(window.LibrarySwitch);
        Require(encrypted.Load().Paused, "Pause setting was lost");
        Press(window.HomeButton);
        window.ShowLocalDraft(source);
        Require(window.Editor.Text == source, "Paused memory affected draft");
        Press(window.MemoryButton);
        Press(window.LibrarySwitch);
        Press(window.HistoryButton);
        Require(window.Records.Items.Count == 0, "Test text was recorded");
        Press(window.LibrarySwitch);
        Require(encrypted.Load().KeepHistory, "History opt-in did not persist");
        fail = false;
        var recorded = window.BeginListeningAsync(false);
        await replay!.Ready.Task.WaitAsync(TimeSpan.FromSeconds(5));
        window.EndListening(false);
        await recorded.WaitAsync(TimeSpan.FromSeconds(10));
        Require(encrypted.Load().History.Single().Text == window.Editor.Text, "History contains wrong draft");
        Press(window.HistoryButton);
        Require(window.Records.Items.Count == 1, "History list failed");
        Capture(window, "history", 1.5);
        Press(window.StylesButton);
        Require(window.StylesPane.IsVisible && window.ChatPeriod.Items.Count == 3, "Missing writing settings");
        window.SceneChat.IsChecked = true;
        window.ChatPeriod.SelectedIndex = (int)SentenceEnd.OmitPeriod;
        Press(window.SaveStyleButton);
        var changed = store.Load(out _);
        Require(changed.WeChatStyle && changed.ChatEnd == SentenceEnd.OmitPeriod, "Scene settings were lost");
        Capture(window, "writing", 1.5);
        Press(window.HomeButton);
        var cancelled = window.BeginListeningAsync(false);
        window.EndListening(true);
        await cancelled.WaitAsync(TimeSpan.FromSeconds(4));
        Require(encrypted.Load().History.Length == 1, "Cancelled speech was retained");

        var options = new SettingsWindow(defaults, false, _ => null);
        Offscreen(options);
        options.Show();
        Capture(options, "preferences", 1.5);
        Require(options.KeysChoice.Items.Count == 5 && options.DeviceChoice.Items.Count > 0, "Missing choices");
        options.KeysChoice.SelectedIndex = 3;
        options.TriggerChoice.SelectedIndex = 1;
        Capture(options, "preferences-changed");
        options.Close();

        var online = new OnlineWindow(new OnlineOptions());
        Offscreen(online);
        online.Show();
        Require(online.UseQwen.IsChecked != true && online.Provider.SelectedIndex == 0 &&
            !online.TextOptions.IsVisible && !online.VoiceOptions.IsVisible, "Online mode should be opt-in");
        Capture(online, "online-off", 1.5);
        online.UseQwen.IsChecked = true;
        online.Provider.SelectedIndex = (int)TextProvider.DeepSeek;
        online.UpdateLayout();
        Require(online.VoiceOptions.IsVisible && online.TextOptions.IsVisible &&
            online.SendTerms.IsChecked != true && online.Automatic.IsChecked != true, "Missing online privacy controls");
        Capture(online, "online-settings", 1.5);
        online.TextKey.Password = "test-only";
        online.Automatic.IsChecked = true;
        online.Provider.SelectedIndex = (int)TextProvider.OpenAI;
        Require(online.TextKey.Password.Length == 0 && online.Automatic.IsChecked != true,
            "Changing the service carried over a key or auto-send permission");
        online.Close();

        var review = new ReviewWindow("明天见。", "明天见。", new OnlinePolish(TextProvider.DeepSeek, "test-only"),
            WritingStyle.Natural);
        Offscreen(review);
        review.Show();
        Require(review.Cloud.IsVisible && review.Draft.Text == "明天见。", "Missing manual action or changed draft");
        Capture(review, "online-review", 1.5);
        review.Close();

        var words = new SettingsWindow(defaults, true, _ => null);
        Offscreen(words);
        words.Show();
        Capture(words, "dictionary-empty");
        foreach (var (from, to) in new[] { ("吉特哈布", "GitHub"), ("无件", "无键"), ("扣德克斯", "Codex") })
        {
            words.HeardBox.Text = from;
            words.WrittenBox.Text = to;
            Press(words.AddButton);
        }
        Require(words.WordList.Items.Count == 3, "Cannot add words");
        Capture(words, "dictionary", 1.5);
        words.HeardBox.Text = "无件";
        words.WrittenBox.Text = "无键2";
        Press(words.AddButton);
        Require(words.ErrorText.IsVisible && words.WordList.Items.Count == 3, "Duplicate words accepted");
        Capture(words, "dictionary-error");
        words.Close();

        var strip = new OverlayWindow();
        Offscreen(strip);
        strip.Show();
        for (int i = 0; i < 31; i++)
        {
            var current = samples.AsSpan(i * samples.Length / 31, samples.Length / 31).ToArray();
            var rms = Math.Sqrt(current.Average(p => p * p));
            strip.UpdateLevel((float)Math.Clamp((20 * Math.Log10(Math.Max(.00001, rms)) + 58) / 46, 0, 1), "00:04");
        }
        Capture(strip, "strip", 2);
        strip.OfferCopy("输入位置已改变");
        Capture(strip, "fallback", 2);
        Require(strip.CopyStrip.IsVisible, "Missing direct copy action");
        strip.ShowNotice("输入位置已改变，点击查看文字", 0);
        Require(!strip.CopyStrip.IsVisible, "Stale copy action");
        Capture(strip, "notice", 2);
        strip.ShowNotice(MainWindow.RecordingErrorNotice, 0);
        Capture(strip, "recording-error-notice", 2);
        strip.Close();
        window.PrepareShutdown();
        window.Close();
        File.Delete(settingsPath);
        File.Delete(store.LibraryPath);
        Console.WriteLine("UI checks passed. No microphone access.");

        void Capture(Window target, string name, double scale = 1)
        {
            target.UpdateLayout();
            var visual = (FrameworkElement)target.Content;
            int width = (int)Math.Ceiling(visual.ActualWidth * scale);
            int height = (int)Math.Ceiling(visual.ActualHeight * scale);
            var image = new RenderTargetBitmap(width, height, 96 * scale, 96 * scale, PixelFormats.Pbgra32);
            image.Render(visual);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(image));
            using var file = File.Create(Path.Combine(output, $"{name}.png"));
            encoder.Save(file);
            Console.WriteLine($"Captured {name} ({width}x{height})");
        }
    }

    private static void Offscreen(Window target)
    {
        target.WindowStartupLocation = WindowStartupLocation.Manual;
        target.Left = -20000;
        target.Top = -20000;
        target.ShowActivated = false;
        target.ShowInTaskbar = false;
    }

    private static void Press(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    internal static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private sealed class Replay(float[] samples) : IAudioInput
    {
        private readonly TaskCompletionSource _end = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Ready { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public float Level { get; private set; }
        public long LastFrameTicks => Environment.TickCount64;
        public bool CaptureEnded => _end.Task.IsCompleted;
        public void Start() { }
        public void Stop() => _end.TrySetResult();
        public void Dispose() => Stop();
        public async IAsyncEnumerable<float[]> Read([EnumeratorCancellation] CancellationToken cancellation)
        {
            await foreach (var frame in Program.Frames(samples))
            {
                cancellation.ThrowIfCancellationRequested();
                var power = frame.Average(x => x * x);
                Level = Math.Clamp((10 * MathF.Log10(Math.Max(power, 1e-9f)) + 58) / 46f, 0f, 1f);
                yield return frame;
                await Task.Delay(16, cancellation);
            }
            Ready.TrySetResult();
            await _end.Task.WaitAsync(cancellation);
        }
    }
}
