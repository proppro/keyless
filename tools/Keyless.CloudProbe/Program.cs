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
            Source = new Uri("pack://application:,,,/Keyless;component/Theme.xaml")
        });
        var status = 1;
        app.Startup += async (_, _) =>
        {
            try
            {
                if (args is ["--input"])
                {
                    await ControlChecks.RunAsync();
                    await InputChecks.Exercise(false);
                    await CheckPushToTalk();
                }
                else await CheckAsync(args[0]);
                status = 0;
            }
            catch (Exception ex) { Console.Error.WriteLine(ex); }
            finally { app.Shutdown(); }
        };
        app.Run();
        return status;
    }

    public static void Require(bool value, string message)
    {
        if (!value) throw new InvalidOperationException(message);
    }

    private static async Task CheckPushToTalk()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var speech = new SyntheticSpeech { Source = "语音输入。" };
            int captures = 0;
            var shell = new CloudWindow(root.FullName, true, () => { captures++; return new TestCapture(); }, speech);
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
        }
        finally { root.Delete(true); }
    }

    private static async Task CheckAsync(string output)
    {
        Directory.CreateDirectory(output);
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var start = new CloudWindow(root.FullName, false);
            Show(start);
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Require(start.Setup.IsVisible && !start.HoldHint.IsVisible && !start.Result.IsVisible, "Missing onboarding");
            var process = Process.GetCurrentProcess();
            process.Refresh();
            Console.WriteLine($"Test process after first layout: working set {process.WorkingSet64} private {process.PrivateMemorySize64} bytes");
            Shot(start, output, "welcome");
            var config = new ConnectionStore(Path.Combine(root.FullName, "api.dat"));
            var first = new ConnectionWindow(config, null, false);
            Show(first);
            Require(first.OpenAi.IsChecked == true && !first.WorkspaceRow.IsVisible && !first.More.IsExpanded &&
                first.Persist.IsChecked != true, "Defaults not minimal");
            var toggle = (System.Windows.Controls.Primitives.ToggleButton)first.More.Template.FindName("MoreToggle", first.More);
            var chevron = (System.Windows.Shapes.Path)toggle.Template.FindName("Arrow", toggle);
            Require(chevron.Stroke != null && chevron.IsVisible, "Text service disclosure is missing");
            Shot(first, output, "connection");
            first.SpeechKey.Password = "fake-key";
            first.Qwen.IsChecked = true;
            toggle.SetCurrentValue(System.Windows.Controls.Primitives.ToggleButton.IsCheckedProperty, true);
            Require(first.More.IsExpanded, "Text options cannot open");
            first.DeepSeek.IsChecked = true;
            first.UpdateLayout();
            Require(first.SpeechKey.Password.Length == 0 && first.WorkspaceRow.IsVisible && first.TextKeyRow.IsVisible, "Stale key");
            first.TextKey.Password = "fake-key";
            first.Automatic.IsChecked = true;
            first.Gpt.IsChecked = true;
            Require(first.TextKey.Password.Length == 0 && first.Automatic.IsChecked == false, "Stale text key or permission");
            Shot(first, output, "advanced");
            first.Close();
            start.Close();
            Require(!root.EnumerateFiles().Any(), "Disconnected app wrote preferences");
            config.Write(new Connection { SpeechKey = "synthetic-key" });
            Require(config.Read()?.SpeechKey == "synthetic-key", "DPAPI did not round trip");
            Require(!System.Text.Encoding.UTF8.GetString(File.ReadAllBytes(Path.Combine(root.FullName, "api.dat"))).Contains("synthetic-key"), "Unprotected key");
            var connected = new CloudWindow(root.FullName, false);
            Show(connected);
            Require(connected.HoldHint.IsVisible && !connected.Setup.IsVisible, "Saved credentials not loaded");
            Shot(connected, output, "ready");
            connected.Close();
            config.Write(null);
            Require(config.Read() == null, "Disconnect did not clear credentials");

            var library = new LibraryStore(new PreferencesStore(Path.Combine(root.FullName, "settings.json")).LibraryPath,
                ConnectionStore.Protect, ConnectionStore.Unprotect);
            library.Save(new PersonalLibrary().Remember("这个稍后讨论。", "晚些时候再聊。", Scene.General, WritingStyle.Natural));
            var speech = new SyntheticSpeech();
            TestCapture? microphone = null;
            var window = new CloudWindow(root.FullName, false, () => microphone = new TestCapture(), speech);
            Show(window);
            var recording = window.BeginAsync(false);
            await speech.Started.Task.WaitAsync(TimeSpan.FromSeconds(3));
            Require(window.StopIcon.IsVisible && !window.Settings.IsEnabled, "Recording UI not visible");
            await Task.Delay(200);
            Shot(window, output, "listening");
            window.End(false);
            await recording.WaitAsync(TimeSpan.FromSeconds(5));
            Require(window.Result.IsVisible && window.Editor.Text == "明天下午四点开会。" && window.Raw.IsVisible, "Correction lost");
            Require(microphone?.Disposed == true, "Capture leaked");
            Shot(window, output, "correction");

            speech.Source = "这个稍后讨论。";
            var saved = window.BeginAsync(false);
            window.End(false);
            await saved.WaitAsync(TimeSpan.FromSeconds(5));
            Require(window.Editor.Text == "晚些时候再聊。" && window.Raw.Text == speech.Source && window.Reason.IsVisible, "Memory was not scoped");
            Shot(window, output, "memory");
            speech.Source = "用 codex 看一下 github 上的 api 文档。";
            var example = window.BeginAsync(false);
            window.End(false);
            await example.WaitAsync(TimeSpan.FromSeconds(5));
            Require(window.Editor.Text.Contains("GitHub") && !window.Raw.IsVisible, "Missing technical terms");
            Shot(window, output, "result");
            window.Editor.Text = "保留手改";
            var cancelled = window.BeginAsync(false);
            window.End(true);
            await cancelled.WaitAsync(TimeSpan.FromSeconds(5));
            Require(window.Editor.Text == "保留手改" && microphone?.Disposed == true, "Cancellation lost last draft");

            speech.Fail = true;
            var error = window.BeginAsync(false);
            window.End(false);
            await error.WaitAsync(TimeSpan.FromSeconds(5));
            Require(window.Editor.Text == "保留手改" && window.Notice.Text.Contains("失败") && library.Load().History.Length == 0,
                "Failure triggered a fallback, changed draft or retained history");
            window.Close();
            var management = new LibraryWindow(library.Load(), false, _ => true, WritingStyle.Natural);
            Show(management);
            Require(management.Records.Items.Count == 1, "Missing saved memory");
            Shot(management, output, "library");
            management.Close();
            Console.WriteLine("Cloud UI checks passed. No physical microphone, external requests or private examples used.");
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
        var visual = (FrameworkElement)window.Content;
        var image = new RenderTargetBitmap((int)Math.Ceiling(visual.ActualWidth * 2), (int)Math.Ceiling(visual.ActualHeight * 2),
            192, 192, PixelFormats.Pbgra32);
        image.Render(visual);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(image));
        using var file = File.Create(Path.Combine(path, name + ".png"));
        encoder.Save(file);
        Console.WriteLine("Captured " + name);
    }

    private sealed class SyntheticSpeech : ISpeechApi
    {
        internal TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal string Source = "明天下午三点，不对，四点开会。";
        internal bool Fail;
        public async Task<string> TranscribeAsync(IAsyncEnumerable<float[]> frames, Preferences preferences,
            WritingStyle style, Action<string> preview, CancellationToken token)
        {
            await foreach (var frame in frames.WithCancellation(token))
            {
                Started.TrySetResult();
                preview("明天下午");
            }
            if (Fail) throw new SpeechApiException("识别失败");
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
