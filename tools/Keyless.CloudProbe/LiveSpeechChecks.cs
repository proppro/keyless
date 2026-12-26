using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Keyless.App;
using Keyless.App.Audio;
using Keyless.App.Native;
using Keyless.Core;
using NAudio.Wave;

namespace Keyless.Probe;

internal static partial class UiChecks
{
    private sealed record SeedConfig(string Speech);
    // Opt-in network test. Only accept the public Mandarin ASR fixture at
    // https://isv-data.oss-cn-hangzhou.aliyuncs.com/ics/MaaS/ASR/test_audio/asr_example_zh.wav
    // No microphone, physical hotkey, personal dictionary or real chat window.
    private static async Task VerifyModelDownload(string sample)
    {
        var root = Directory.CreateTempSubdirectory("Keyless.ModelCheck.");
        try
        {
            var folder = Path.Combine(root.FullName, "SenseVoice");
            using var ct = new CancellationTokenSource(TimeSpan.FromMinutes(5));
            await OfflineSpeech.DownloadAsync(folder, new Progress<string>(s =>
            {
                if (!s.Contains('%') || s.EndsWith("0%", StringComparison.Ordinal)) Console.WriteLine(s);
            }), ct.Token);
            Require(OfflineSpeech.Installed(folder), "No offline model after download");
            await TestOffline(sample, folder);
        }
        finally { root.Delete(true); }
    }

    private static async Task TestOffline(string sample, string directory)
    {
        using var speech = new OfflineSpeech(directory);
        using var input = new SampleInput(File.ReadAllBytes(sample), () => { });
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(35));
        int previews = 0;
        input.Start();
        var result = speech.TranscribeAsync(input.Read(deadline.Token), new(), WritingStyle.Natural,
            _ => previews++, deadline.Token);
        await Task.WhenAny(result, input.Finished.Task);
        input.Stop();
        var final = await result;
        Require(final.Length >= 8 && previews > 0, "Missing offline transcript");
        Console.WriteLine($"SenseVoice passed: {previews} phrase updates, {final.Length} characters.");
    }

    private static async Task LiveSeed(string sample, string folder, bool qwen = false)
    {
        byte[] wav = File.ReadAllBytes(sample);
        Require(Convert.ToHexString(SHA256.HashData(wav)) ==
            "A1BD32DC78493C123F9625A66DEEE562AED2895F53FBC39F2CCA3BE7E6F4F20F", "Expected public ASR fixture");
        var profile = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Keyless");
        ISpeechApi api;
        if (qwen)
        {
            api = new ConnectionStore(Path.Combine(profile, "qwen.dat")).Read()?.CreateSpeech()
                ?? throw new InvalidOperationException("Connect Qwen first");
        }
        else
        {
            string key = new ProtectedStore<SeedConfig>(Path.Combine(profile, "providers.dat")).Read()?.Speech ?? "";
            Require(key.Length != 0, "Connect Doubao Speech first");
            api = new DoubaoSpeech(key, ms => Console.WriteLine($"Recognized {ms} ms"));
        }
        var root = Directory.CreateTempSubdirectory();
        Directory.CreateDirectory(folder);
        try
        {
            new PreferencesStore(Path.Combine(root.FullName, "settings.json")).Save(new() { UsePaste = true });
            var info = new ProcessStartInfo(Environment.ProcessPath!) {
                UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardInput = true, CreateNoWindow = true
            };
            info.ArgumentList.Add(qwen ? "--live-qwen-recipient" : "--live-seed-recipient");
            info.ArgumentList.Add(Path.GetFullPath(folder));
            using var child = Process.Start(info)!;
            var input = new SampleInput(wav, () => child.StandardInput.WriteLine("start"));
            var shell = new CloudWindow(root.FullName, false, () => input, api);
            Application.Current.MainWindow = shell;
            Show(shell);
            bool inserted = false;
            shell.InputTrace = message =>
            {
                Console.WriteLine(message);
                if (message.StartsWith("outcome=Inserted", StringComparison.Ordinal)) inserted = true;
            };
            try
            {
                Require(await child.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(12)) == "ready",
                    "Input window not ready");
                child.Refresh();
                Require(child.MainWindowHandle != 0 && child.MainWindowHandle == InputTarget.GetForegroundWindow(),
                    "Refusing to type outside the isolated test window");
                var task = shell.BeginAsync(true);
                await Task.WhenAny(input.Finished.Task, task).WaitAsync(TimeSpan.FromSeconds(24));
                child.StandardInput.WriteLine("stop");
                shell.End(false);
                await task.WaitAsync(TimeSpan.FromSeconds(16));
                Require(inserted && shell.Editor.Text.Length == 0, "No confirmed delivery. " + shell.Notice.Text);
                child.StandardInput.WriteLine("done");
                await child.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(8));
                Console.WriteLine(await child.StandardOutput.ReadToEndAsync());
                Require(child.ExitCode == 0, "Streaming assertions failed");
            }
            finally
            {
                if (!child.HasExited) child.Kill();
                shell.Close();
            }
        }
        finally { root.Delete(true); }
    }

    private sealed class SampleInput(byte[] wav, Action start) : IAudioInput
    {
        internal TaskCompletionSource Finished { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public float Level { get; private set; }
        public long LastFrameTicks { get; private set; }
        public bool CaptureEnded { get; private set; }
        public void Start() => LastFrameTicks = Environment.TickCount64;
        public void Stop() => CaptureEnded = true;
        public void Dispose() => Stop();
        public async IAsyncEnumerable<float[]> Read([EnumeratorCancellation] CancellationToken token)
        {
            using var reader = new WaveFileReader(new MemoryStream(wav));
            var samples = reader.ToSampleProvider();
            start();
            var clock = Stopwatch.StartNew();
            int total = 0;
            while (!CaptureEnded)
            {
                var data = new float[320];
                int count = samples.Read(data);
                if (count == 0) break;
                total += count;
                var wait = TimeSpan.FromSeconds(total / 16000d) - clock.Elapsed;
                if (wait > TimeSpan.Zero) await Task.Delay(wait, token);
                LastFrameTicks = Environment.TickCount64;
                Level = data.Max(MathF.Abs);
                yield return data[..count];
            }
            Finished.TrySetResult();
            while (!CaptureEnded) await Task.Delay(5, token);
        }
    }

    // The child receives only timing signals. All text arrives through Windows input.
    private static async Task LiveRecipient(string folder, bool qwen = false)
    {
        var box = new TextBox
        {
            Style = null, FontSize = 20, TextWrapping = TextWrapping.Wrap, AcceptsReturn = true,
            Background = Brushes.White, Foreground = Brushes.Black, BorderThickness = new Thickness(0),
            Padding = new Thickness(12), Height = 120, VerticalScrollBarVisibility = ScrollBarVisibility.Auto
        };
        var status = new TextBlock { FontSize = 14, Foreground = Brushes.SeaGreen, HorizontalAlignment = HorizontalAlignment.Right };
        var label = new TextBlock { Text = qwen ? "千问  ·  3.1 Flash" : "豆包  ·  流式语音识别 2.0", FontSize = 15, FontWeight = FontWeights.Medium, Foreground = Brushes.Black };
        var row = new Grid { Margin = new Thickness(0, 0, 0, 14), Children = { label, status } };
        var field = new Border { Child = box, Background = Brushes.White, Padding = new Thickness(3),
            CornerRadius = new CornerRadius(10), BorderThickness = new Thickness(1), BorderBrush = Brushes.LightGray };
        var body = new Border
        {
            Background = new SolidColorBrush(Color.FromRgb(248, 248, 245)), Padding = new Thickness(22),
            Child = new StackPanel { Children = { row, field } }
        };
        var window = new Window { Title = "Keyless · 独立输入框测试", Content = body, Width = 550,
            SizeToContent = SizeToContent.Height, WindowStartupLocation = WindowStartupLocation.CenterScreen };
        window.Show();
        window.Activate();
        box.Focus();
        await Task.Delay(300);
        Require(window.IsActive && box.IsKeyboardFocused, "No focus in test box");
        Console.WriteLine("ready");
        Task<string?> Signal() => Task.Run(Console.ReadLine);
        Require(await Signal() == "start", "No start signal");
        var clock = Stopwatch.StartNew();
        var stop = Signal();
        int steps = 0;
        string last = "";
        while (!stop.IsCompleted && clock.Elapsed.TotalSeconds < 22)
        {
            status.Text = $"听写中   {clock.Elapsed.TotalSeconds:0.00} 秒";
            if (box.Text != last && box.Text.Length > 0)
            {
                last = box.Text;
                Console.WriteLine($"Live {clock.ElapsedMilliseconds} ms, {last.Length} chars");
                Shot(window, folder, $"live-{++steps:00}");
            }
            await Task.Delay(30);
        }
        Require(await stop == "stop", "Expected end of audio");
        status.Text = "正在整理";
        Require(await Signal() == "done", "Missing completion");
        await Task.Delay(200);
        status.Text = "听写完成";
        Shot(window, folder, "final");
        Console.WriteLine($"Live revisions {steps}, final {box.Text.Length} chars");
        Require(steps >= 2 && box.Text.Length >= 14 && box.Text.Length < 40 && box.IsKeyboardFocused,
            "Missing or duplicated transcript");
        window.Close();
    }
}
