using System.Diagnostics;
using System.Windows;
using System.Windows.Interop;
using Keyless.App;
using Keyless.Core;

namespace Keyless.Probe;

// Explicit opt-in. Real default microphone, simulated key state, offline consumer.
// No global key injection, saved audio, online services or access to the user's profile.
internal static class MicrophoneTiming
{
    private sealed class Counter : ISpeechApi
    {
        internal long Samples;
        internal bool FirstFrameHasSignal;
        public async Task<string> TranscribeAsync(IAsyncEnumerable<float[]> frames, Preferences prefs,
            WritingStyle style, Action<string> preview, CancellationToken ct)
        {
            await Task.Delay(1050, ct);
            await foreach (var frame in frames.WithCancellation(ct))
            {
                if (Samples == 0) FirstFrameHasSignal = frame.Any(v => v != 0);
                Samples += frame.Length;
            }
            return "";
        }
    }

    internal static async Task MeasureAsync()
    {
        var root = Directory.CreateTempSubdirectory("KeylessTiming-");
        var sink = new Counter();
        var host = new CloudWindow(root.FullName, false, () => throw new InvalidOperationException("Cold fallback"), sink)
        {
            ShowActivated = false, ShowInTaskbar = false, Left = -20000, Top = -20000,
            WindowStartupLocation = WindowStartupLocation.Manual
        };
        host.Show();
        try
        {
            var handle = new WindowInteropHelper(host).Handle;
            for (int i = 0; i < 6; i++)
            {
                sink.Samples = 0;
                var sw = Stopwatch.StartNew();
                PreparedInput? mic = null;
                host.PrepareCapture(() => mic = new PreparedInput(""));
                using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                while (!host.DevicePrepared) await Task.Delay(5, deadline.Token);
                var setup = sw.Elapsed.TotalMilliseconds;
                bool down = false;
                double edge = -1, confirmed = -1;
                Task? run = null;
                // The trial UI prevents any overlay or delivery to an external application.
                using var key = new RightControl(() =>
                {
                    confirmed = sw.Elapsed.TotalMilliseconds;
                    run = host.BeginAsync(false);
                }, host.End, press: () => { edge = sw.Elapsed.TotalMilliseconds; host.StartPending(); },
                    abandon: host.CancelPending, triggerDown: vk => vk == 0xA3 && down);
                UiChecks.Require(key.Enable(handle), "Timer unavailable");
                await Task.Delay(90 + i * 7);
                sw.Restart();
                long origin = Stopwatch.GetTimestamp();
                down = true;
                await Task.Delay(510);
                down = false;
                if (run == null || mic == null) throw new InvalidOperationException("No confirmed hold");
                await run.WaitAsync(deadline.Token);
                double first = Stopwatch.GetElapsedTime(origin, mic.FirstPacket).TotalMilliseconds;
                double start = Stopwatch.GetElapsedTime(origin, mic.StartedAt).TotalMilliseconds;
                Console.WriteLine($"#{i+1} setup={setup:F1} edge={edge:F1} start={start:F1} first={first:F1} hold={confirmed:F1} ms firstSignal={sink.FirstFrameHasSignal} captured={mic.SamplesCaptured} received={sink.Samples}");
                UiChecks.Require(first > 0 && confirmed > first && sink.Samples > 0 && sink.Samples == mic.SamplesCaptured,
                    "Delayed reader missed early audio");
            }
        }
        finally { host.Close(); root.Delete(true); }
    }
}
