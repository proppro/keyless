using System.Diagnostics;
using System.Threading.Channels;
using Keyless.Speech;

namespace Keyless.Probe;

internal static class Latency
{
    // Feed audio at wall-clock speed in capture-sized packets. Measure only from the last
    // packet to the final transcript, including any work still queued on the speech worker.
    public static async Task<int> RunAsync(string models, string waves)
    {
        var init = Stopwatch.StartNew();
        using var engine = new SpeechEngine(Path.GetFullPath(models));
        Console.WriteLine($"Model ready in {init.ElapsedMilliseconds} ms.");
        var measurements = new List<double>();
        int empty = 0;
        var files = Directory.GetFiles(waves, "*.wav").Order().ToArray();
        if (files.Length == 0) throw new InvalidDataException("No WAV files.");
        foreach (var wave in files)
        {
            var samples = Program.ReadWave(wave);
            // Simulate a quick stop. Long trailing silence in TTS files lets VAD finish
            // before Stop, artificially reducing this metric. Retain 80 ms past -46 dBFS.
            var last = Array.FindLastIndex(samples, s => MathF.Abs(s) >= .005f);
            if (last >= 0)
                samples = samples[..Math.Min(samples.Length, last + 1 + SpeechEngine.SampleRate * 80 / 1000)];
            var queue = Channel.CreateBounded<float[]>(250);
            var run = Task.Run(() => engine.TranscribeAsync(queue.Reader.ReadAllAsync()));
            int position = 0;
            var replay = Stopwatch.StartNew();
            await foreach (var frame in Program.Frames(samples))
            {
                position += frame.Length;
                var wait = TimeSpan.FromSeconds((double)position / SpeechEngine.SampleRate) - replay.Elapsed;
                if (wait > TimeSpan.Zero) await Task.Delay(wait);
                if (!queue.Writer.TryWrite(frame)) throw new InvalidOperationException("Audio queue overflow.");
            }
            var stop = Stopwatch.StartNew();
            queue.Writer.Complete();
            var result = await run;
            var elapsed = stop.Elapsed.TotalMilliseconds;
            if (result.Length == 0) empty++;
            measurements.Add(elapsed);
            Console.WriteLine($"{Path.GetFileName(wave)}  {samples.Length / 16000d:F2}s  {elapsed:F1}ms");
        }
        measurements.Sort();
        double Quantile(double q) => measurements[(int)Math.Ceiling(measurements.Count * q) - 1];
        Console.WriteLine($"n={files.Length} empty={empty} median={Quantile(.5):F1}ms " +
            $"p95={Quantile(.95):F1}ms max={measurements[^1]:F1}ms");
        return empty == 0 ? 0 : 1;
    }
}
