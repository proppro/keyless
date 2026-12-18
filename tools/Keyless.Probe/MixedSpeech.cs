using System.Diagnostics;
using System.Text.RegularExpressions;
using Keyless.Core;
using Keyless.Speech;

namespace Keyless.Probe;

internal static class MixedSpeech
{
    public static async Task<int> CheckAsync(string models, string wave, bool math)
    {
        var prefs = new Preferences();
        using var engine = new SpeechEngine(models);
        var hotwords = SpeechVocabulary.Hotwords(prefs, prefs.Style);
        var result = await engine.TranscribeDraftAsync(Program.Frames(Program.ReadWave(wave)), hotwords, true);
        Console.WriteLine($"Enhanced={engine.Enhanced}, transcription={result.Punctuated}");
        if (math)
        {
            if (!engine.Enhanced || !result.Raw.Contains("微分形式") || !result.Raw.Contains("微分几何"))
                throw new InvalidDataException("The reference mathematics recording did not transcribe correctly.");
            return 0;
        }
        // Check the full time range in both numeral systems. Keep the opening
        // homophone visible as a separate quality signal in the build log.
        string text = result.Raw.Replace("九", "9").Replace("五", "5");
        Console.WriteLine($"Reference opening match={text.StartsWith("开放", StringComparison.Ordinal)}");
        if ((!engine.Enhanced && !text.StartsWith("开放", StringComparison.Ordinal)) ||
            !Regex.IsMatch(text, @"开[放饭]时间[：:，, ]*早上9点[至到]下午5点") || engine.PunctuationUnavailable)
        {
            if (engine.Enhanced)
            {
                var unbiased = await engine.TranscribeAsync(Program.Frames(Program.ReadWave(wave)));
                Console.WriteLine($"Without hotwords={unbiased}");
            }
            throw new InvalidDataException("The reference time range did not transcribe correctly.");
        }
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
            if (result.FellBack) throw new InvalidDataException($"Precision inference failed on {row[0]}");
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
