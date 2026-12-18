using System.Diagnostics;
using System.Text;
using Keyless.Speech;
using NAudio.Wave;

namespace Keyless.Probe;

internal static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;
        if (args is ["--notes" or "--skip-notes", var modelFolder, var recording, var results])
            return UiChecks.RunNotes(modelFolder, recording, results, args[0] == "--skip-notes");
        if (args is ["--check-dictation" or "--check-math", var packagedModels, var sample])
            return MixedSpeech.CheckAsync(packagedModels, sample, args[0] == "--check-math").GetAwaiter().GetResult();
        if (args is ["--mixed", var directory, var manifest, var recordings])
            return MixedSpeech.RunAsync(directory, manifest, recordings).GetAwaiter().GetResult();
        if (args is ["--perf", var folder, var samples])
            return Performance.RunAsync(folder, samples).GetAwaiter().GetResult();
        if (args is ["--ui", var wave, var output]) return UiChecks.Run(wave, output);
        if (args is ["--latency", var modelPath, var wavPath])
            return Latency.RunAsync(modelPath, wavPath).GetAwaiter().GetResult();
        if (args is ["--input"] or ["--input", "--wait"]) return UiChecks.RunInput(args.Length == 2);
        if (args is ["--fleurs", var models, var data, var split, var language])
            return Corpus.RunAsync(models, data, split, language).GetAwaiter().GetResult();
        return RunSpeechAsync(args).GetAwaiter().GetResult();
    }

    private static async Task<int> RunSpeechAsync(string[] args)
    {
        if (args.Length < 2)
        {
            Console.Error.WriteLine("Usage: Keyless.Probe <models> <folder-of-wavs> [repeats] [threads] [language]");
            return 2;
        }
        var repeats = args.Length > 2 ? int.Parse(args[2]) : 1;
        var threads = args.Length > 3 ? int.Parse(args[3]) : 0;
        var language = args.Length > 4 ? args[4] : "zh";
        var watch = Stopwatch.StartNew();
        using var engine = new SpeechEngine(Path.GetFullPath(args[0]), threads, language);
        Console.WriteLine($"Model ready in {watch.ElapsedMilliseconds} ms (threads={threads}, language={language})");
        var files = Directory.GetFiles(args[1], "*.wav").Order().ToArray();
        if (files.Length == 0) throw new InvalidDataException("No WAV files.");
        int failed = 0;
        foreach (var file in files)
        {
            var samples = ReadWave(file);
            var times = new List<double>();
            string text = "";
            for (int i = 0; i < repeats; ++i)
            {
                watch.Restart();
                text = await engine.TranscribeAsync(Frames(samples));
                times.Add(watch.Elapsed.TotalMilliseconds);
            }
            times.Sort();
            var median = times[times.Count / 2];
            var duration = samples.Length / (double)SpeechEngine.SampleRate;
            if (string.IsNullOrWhiteSpace(text)) failed++;
            Console.WriteLine($"{Path.GetFileName(file)}\t{duration:F2} s\t{median:F0} ms\tRTF={median / (1000 * duration):F3}\t{text}");
        }
        var silence = await engine.TranscribeAsync(Frames(new float[SpeechEngine.SampleRate * 4]));
        if (silence != "") throw new InvalidOperationException("Silence produced text");
        Console.WriteLine("Silence check passed.");
        return failed == 0 ? 0 : 1;
    }

    internal static float[] ReadWave(string file)
    {
        using var reader = new WaveFileReader(file);
        var format = reader.WaveFormat;
        if (format.SampleRate != SpeechEngine.SampleRate || format.Channels != 1)
            throw new InvalidDataException($"Expected 16 kHz mono, got {format}");
        var source = reader.ToSampleProvider();
        var samples = new float[reader.SampleCount];
        int offset = 0;
        while (offset < samples.Length)
        {
            var read = source.Read(samples.AsSpan(offset));
            if (read == 0) break;
            offset += read;
        }
        return samples[..offset];
    }

    internal static async IAsyncEnumerable<float[]> Frames(float[] samples)
    {
        await Task.Yield();
        const int frame = 640;
        for (int i = 0; i < samples.Length; i += frame)
            yield return samples[i..Math.Min(i + frame, samples.Length)];
    }
}
