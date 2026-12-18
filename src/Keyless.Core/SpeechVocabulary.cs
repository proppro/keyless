namespace Keyless.Core;

public static class SpeechVocabulary
{
    // Keep the recognition prompt short. Never pass whole sentences, numbers,
    // punctuation, control tokens or the original misrecognition to the model.
    public static string Hotwords(Preferences prefs, WritingStyle style)
    {
        if (style == WritingStyle.Verbatim || !prefs.TechnicalTerms) return "";
        List<string> terms = ["Codex", "GitHub", "API", "Keyless", "Python"];
        int defaults = terms.Count;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var rule in prefs.Words.Reverse())
        {
            string name = rule.Written.Trim();
            if (name.Length is < 2 or > 24 ||
                !name.All(c => char.IsAsciiLetter(c) || c is >= '一' and <= '鿿')) continue;
            if (!seen.Add(name)) continue;
            int prior = terms.FindIndex(v => v.Equals(name, StringComparison.OrdinalIgnoreCase));
            if (prior < 0) terms.Add(name);
            else if (prior < defaults) terms[prior] = name;
            if (terms.Count >= defaults + 8) break;
        }
        return string.Join(',', terms);
    }
}
