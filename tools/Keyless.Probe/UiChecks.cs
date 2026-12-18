using System.Diagnostics;
using System.Runtime.CompilerServices;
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

    public static int RunNotes(string models, string wav, string output, bool skip) => RunWpf(async () =>
    {
        Directory.CreateDirectory(output);
        string path = Path.Combine(output, $"check-{Guid.NewGuid():N}.json");
        var store = new PreferencesStore(path);
        var samples = Program.ReadWave(wav);
        var replay = new Replay(samples);
        var window = new MainWindow(store, _ => replay, false);
        Offscreen(window);
        window.Show();
        try
        {
            await window.LoadEngineAsync(models);
            Require(window.EngineReady, window.Message.Text);
            window.NotesMode.IsChecked = true;
            Require(store.Load(out _).NotesMode, "Notes mode was not saved");
            var session = window.BeginListeningAsync(false);
            await replay.Ready.Task.WaitAsync(TimeSpan.FromSeconds(90));
            var latency = Stopwatch.StartNew();
            window.EndListening(false);
            string? preview = null;
            while (!session.IsCompleted && latency.Elapsed.TotalSeconds < 90)
            {
                if (window.NotePreview.IsVisible)
                {
                    Console.WriteLine($"First draft after {latency.ElapsedMilliseconds} ms");
                    preview = window.NotePreview.Text;
                    if (skip) Press(window.ListenButton);
                    break;
                }
                await Task.Delay(20);
            }
            await session.WaitAsync(TimeSpan.FromSeconds(95));
            string notes = window.Editor.Text;
            Console.WriteLine($"{window.StateText.Text} {window.ResultNote.Text} {latency.ElapsedMilliseconds} ms {window.Message.Text}");
            Console.WriteLine(notes);
            Require(window.Compare.IsVisible && !window.Learn.IsVisible && notes.Contains('　'), "Missing grouped notes");
            Require(!window.Message.Text.Contains("精听未"), "Precision failed");
            if (skip) Require(preview == notes && window.ResultNote.Text.Contains("原句纪要"), "Skip lost the draft");
            if (!skip && File.Exists(Path.Combine(models, "precision", "writer.gguf")) && preview != null)
                Require(window.ResultNote.Text.Contains("本地 AI"), "Semantic model fell back to local rules");
            Capture(window, output, "notes-compact");
            window.Height = 448;
            Capture(window, output, "notes");
            window.OriginalMode.IsChecked = true;
            Console.WriteLine($"Raw: {window.Editor.Text}");
            Require(window.Editor.Text.Length > 0 && window.Editor.Text != notes, "Original unavailable");
            window.NotesMode.IsChecked = true;
            Require(window.Editor.Text == notes, "Switching back lost the result");
            window.Editor.AppendText("手动修改");
            window.NaturalMode.IsChecked = true;
            Require(window.Editor.Text.EndsWith("手动修改"), "Lost manual edit");
            Require(!System.Text.RegularExpressions.Regex.Unescape(File.ReadAllText(path)).Contains("手动修改"), "Persisted transcript");
        }
        finally
        {
            window.PrepareShutdown();
            window.Close();
            File.Delete(path);
        }
    });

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
        window.Width = window.MinWidth;
        window.Height = window.MinHeight;
        Capture(window, "compact");
        window.Width = 540;
        window.Height = 356;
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

        var options = new SettingsWindow(defaults, false, _ => null);
        Offscreen(options);
        options.Show();
        Capture(options, "preferences", 1.5);
        Require(options.KeysChoice.Items.Count == 5 && options.DeviceChoice.Items.Count > 0, "Missing choices");
        options.KeysChoice.SelectedIndex = 3;
        options.TriggerChoice.SelectedIndex = 1;
        Capture(options, "preferences-changed");
        options.Close();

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
        Console.WriteLine("UI checks passed. No microphone access.");

        void Capture(Window target, string name, double scale = 1) => UiChecks.Capture(target, output, name, scale);
    }

    private static void Capture(Window target, string output, string name, double scale = 1)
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
