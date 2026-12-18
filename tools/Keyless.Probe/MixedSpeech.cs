using System.Diagnostics;
using System.Text.RegularExpressions;
using Keyless.Core;
using Keyless.Speech;

namespace Keyless.Probe;

internal static class MixedSpeech
{
    public static async Task<int> CheckAsync(string models, string wave)
    {
        var prefs = new Preferences();
        using var engine = new SpeechEngine(models);
        var hotwords = SpeechVocabulary.Hotwords(prefs, prefs.Style);
        var result = await engine.TranscribeDraftAsync(Program.Frames(Program.ReadWave(wave)), hotwords, true);
        Console.WriteLine($"Enhanced={engine.Enhanced}, transcription={result.Punctuated}");
        if (!result.Raw.Contains("开放") || !result.Raw.Contains("下午") || engine.PunctuationUnavailable)
            throw new InvalidDataException("The reference recording did not transcribe correctly.");
        var silence = await engine.TranscribeDraftAsync(Program.Frames(new float[32000]), hotwords, true);
        if (silence.Raw.Length != 0) throw new InvalidDataException("Silence produced text.");
        return 0;
    }

    // Only use explicitly supplied test recordings. The desktop app never records a corpus.
    public static async Task<int> RunAsync(string models, string manifest, string recordings)
    {
        var prefs = new Preferences();
        var writer = new Writing(prefs.Words, prefs.TechnicalTerms);
        using var engine = new SpeechEngine(models);
        var words = SpeechVocabulary.Hotwords(prefs, prefs.Style);
        var rows = File.ReadLines(manifest).Select(line => line.Split('\t')).ToArray();
        if (rows.Length == 0 || rows.Any(r => r.Length != 3 || Path.GetFileName(r[0]) != r[0]))
            throw new InvalidDataException("Expected file name, reference text and comma-separated terms.");
        var vocabulary = rows.SelectMany(r => r[2].Split(',')).Where(t => t != "-").Distinct().ToArray();
        int expected = 0, recognized = 0, written = 0, falseAlarms = 0, exact = 0;
        foreach (var row in rows)
        {
            var pcm = Program.ReadWave(Path.Combine(recordings, row[0]));
            var sw = Stopwatch.StartNew();
            var result = await engine.TranscribeDraftAsync(Program.Frames(pcm), words, true);
            var plan = DictationPlan.Create(prefs, writer, result.Punctuated, prefs.Style, Scene.General);
            sw.Stop();
            if (plan.Text == row[1]) exact++;
            foreach (var term in vocabulary)
            {
                var pattern = @"(?<![a-zA-Z0-9_])" + Regex.Escape(term) + @"(?![a-zA-Z0-9_])";
                int count = row[2].Split(',').Count(t => t == term);
                expected += count;
                recognized += Math.Min(count, Regex.Count(result.Raw, pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant));
                int formatted = Regex.Count(plan.Text, pattern);
                written += Math.Min(count, formatted);
                falseAlarms += Math.Max(0, formatted - count);
            }
            Console.WriteLine($"{row[0]}\t{sw.ElapsedMilliseconds} ms\t{result.Raw}\t{plan.Text}");
        }
        Console.WriteLine($"raw={recognized}/{expected} formatted={written}/{expected} unexpected={falseAlarms} exact={exact}/{rows.Length}");
        return 0;
    }
}
