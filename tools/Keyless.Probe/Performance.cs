using System.Diagnostics;
using Keyless.Core;
using Keyless.Speech;

namespace Keyless.Probe;

internal static class Performance
{
    public static async Task<int> RunAsync(string models, string waves)
    {
        const string sentence = "明天上午九点开会，记得带上最新的测试结果，下午整理完发给我。";
        var longText = string.Concat(Enumerable.Repeat(sentence, 24));
        var words = Enumerable.Range(0, 198).Select(i => new WordRule($"客户{i}", $"客户编号{i}"))
            .Append(new("吉特哈布", "GitHub")).Append(new("无键", "Keyless")).ToArray();
        var writer = new Writing(words);
        var empty = new Writing([]);
        Measure("default", () => empty.Format(sentence, WritingStyle.Natural));
        var small = new Writing(words.TakeLast(10));
        Measure("10 short", () => small.Format(sentence, WritingStyle.Natural));
        Measure("200 short", () => writer.Format(sentence, WritingStyle.Natural));
        Measure("200 long", () => writer.Format(longText, WritingStyle.Natural));
        var mixed = "嗯，打开吉特哈布，" + longText + "无键。";
        Measure("200 mixed", () => writer.Format(mixed, WritingStyle.Natural));
        var dense = string.Concat(Enumerable.Repeat("无键，吉特哈布，客户125，客户19。", 10));
        Measure("200 dense", () => writer.Format(dense, WritingStyle.Natural));
        Measure("200 rebuild+short", () => new Writing(words).Format(sentence, WritingStyle.Natural));

        var clips = Directory.GetFiles(waves, "*.wav").Order().Select(Program.ReadWave).ToArray();
        if (clips.Length == 0) throw new InvalidDataException("No WAV files.");
        var timer = Stopwatch.StartNew();
        using var engine = new SpeechEngine(Path.GetFullPath(models));
        Console.WriteLine($"init={timer.ElapsedMilliseconds}ms");
        await engine.TranscribeAsync(Program.Frames(clips[0]));
        var timings = new List<double>();
        long bytes = 0;
        for (int pass = 0; pass < 3; pass++)
        {
            foreach (var clip in clips)
            {
                var allocated = GC.GetTotalAllocatedBytes(true);
                timer.Restart();
                var result = await engine.TranscribeAsync(Program.Frames(clip));
                timer.Stop();
                bytes += GC.GetTotalAllocatedBytes(true) - allocated;
                timings.Add(timer.Elapsed.TotalMilliseconds);
                if (string.IsNullOrWhiteSpace(result)) throw new InvalidDataException("Empty transcript");
            }
        }
        timings.Sort();
        Console.WriteLine($"whole clip n={timings.Count} mean={timings.Average():F2}ms " +
            $"p50={timings[(timings.Count - 1) / 2]:F2}ms managed={bytes / timings.Count}B/clip");
        return 0;
    }

    private static void Measure(string label, Func<string> run)
    {
        var watch = Stopwatch.StartNew();
        int iterations = 0;
        do { _ = run(); iterations++; } while (watch.ElapsedMilliseconds < 200);
        var times = new double[7];
        var allocations = new double[7];
        for (int round = 0; round < times.Length; round++)
        {
            long start = GC.GetAllocatedBytesForCurrentThread();
            int length = 0;
            watch.Restart();
            for (int i = 0; i < iterations; i++) length += run().Length;
            watch.Stop();
            allocations[round] = (GC.GetAllocatedBytesForCurrentThread() - start) / (double)iterations;
            times[round] = watch.Elapsed.TotalNanoseconds / iterations;
            GC.KeepAlive(length);
        }
        Array.Sort(times);
        Array.Sort(allocations);
        Console.WriteLine($"{label}: {times[3]:F1}ns {allocations[3]:F1}B/op");
    }
}
