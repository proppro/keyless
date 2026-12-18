using System.Diagnostics;
using System.Text;
using System.Security.Cryptography;
using Keyless.Speech;

namespace Keyless.Probe;

/// <summary>Google FLEURS cmn_hans_cn. Accept the unmodified TSV and unpacked WAV directory.</summary>
internal static class Corpus
{
    public static async Task<int> RunAsync(string models, string data, string split, string language)
    {
        var init = Stopwatch.StartNew();
        using var engine = new SpeechEngine(Path.GetFullPath(models), language: language);
        Console.WriteLine($"{split} / {language} / model ready {init.ElapsedMilliseconds} ms");
        int total = 0, errors = 0, empty = 0, perfect = 0;
        long samples = 0;
        using var transcripts = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var times = new List<double>();
        foreach (var row in File.ReadLines(Path.Combine(data, split + ".tsv")))
        {
            var columns = row.Split('\t');
            var file = Path.GetFileName(columns[1]);
            var reference = Normalize(columns[2]);
            var pcm = Program.ReadWave(Path.Combine(data, split, file));
            samples += pcm.Length;
            var watch = Stopwatch.StartNew();
            var transcript = await engine.TranscribeDraftAsync(Program.Frames(pcm), "", false);
            if (transcript.FellBack) throw new InvalidDataException($"Precision inference failed on {file}");
            var hypothesis = transcript.Raw;
            times.Add(watch.Elapsed.TotalMilliseconds);
            transcripts.AppendData(Encoding.UTF8.GetBytes(hypothesis + "\n"));
            var output = Normalize(hypothesis);
            total += reference.Length;
            errors += Distance(reference, output);
            if (output.Length == 0) empty++;
            if (output == reference) perfect++;
            if (times.Count % 50 == 0) Console.WriteLine($"{times.Count} files, CER {100d * errors / total:F2}%");
        }
        if (total == 0) throw new InvalidDataException("Empty corpus");
        Console.WriteLine($"transcript-sha256={Convert.ToHexString(transcripts.GetHashAndReset())}");
        times.Sort();
        double seconds = samples / (double)SpeechEngine.SampleRate;
        Console.WriteLine($"files={times.Count} duration={seconds:F2}s chars={total} edits={errors} " +
            $"CER={100d * errors / total:F3}% full_match={perfect} empty={empty}");
        Console.WriteLine($"processing={times.Sum() / 1000:F2}s RTF={times.Sum() / 1000 / seconds:F4} " +
            $"p50={times[times.Count / 2]:F0}ms p95={times[(int)(times.Count * .95)]:F0}ms");
        return 0;
    }

    private static string Normalize(string text) =>
        new(text.Normalize(NormalizationForm.FormKC).ToLowerInvariant().Where(char.IsLetterOrDigit).ToArray());

    private static int Distance(string a, string b)
    {
        var row = Enumerable.Range(0, b.Length + 1).ToArray();
        for (int i = 1; i <= a.Length; i++)
        {
            int previous = row[0];
            row[0] = i;
            for (int j = 1; j <= b.Length; j++)
            {
                int old = row[j];
                row[j] = Math.Min(Math.Min(old, row[j - 1]) + 1, previous + (a[i - 1] == b[j - 1] ? 0 : 1));
                previous = old;
            }
        }
        return row[^1];
    }
}
