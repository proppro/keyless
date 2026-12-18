namespace Keyless.Core;

/// <summary>A proposed local preference. Only explicit acceptance writes settings.</summary>
public sealed record Learning(string Label, Preferences Next)
{
    public static Learning? Propose(Preferences prefs, string raw, WritingStyle style, Scene scene,
        string before, string after, (int Start, int Length)? selected = null)
    {
        if (style is WritingStyle.Verbatim or WritingStyle.Notes || before == after || before.Length is 0 or > 8192 ||
            after.Length is 0 or > 8192 || !TextDelivery.CanType(after)) return null;
        var ending = after == before + "。" ? SentenceEnd.KeepPeriod :
            before == after + "。" ? SentenceEnd.OmitPeriod : SentenceEnd.Default;
        if (ending != SentenceEnd.Default)
        {
            var next = prefs.WithEnding(scene, ending);
            string scope = scene switch
            {
                Scene.Chat => "聊天软件", Scene.Document => "文档", Scene.Editor => "编辑器", _ => "普通听写"
            };
            string action = ending == SentenceEnd.KeepPeriod ? "句末加句号" : "省略末尾句号";
            return Reproduces(next) ? new($"记住 · {scope}{action}", next) : null;
        }

        // A selected word is an explicit boundary even inside unsegmented Chinese.
        if (selected is { } span && span.Start >= 0 && span.Length is >= 2 and <= 16 &&
            span.Start <= before.Length - span.Length)
        {
            var tail = before[(span.Start + span.Length)..];
            if (after.Length > span.Start + tail.Length &&
                after.AsSpan().StartsWith(before.AsSpan(0, span.Start)) && after.EndsWith(tail, StringComparison.Ordinal))
            {
                var from = before.Substring(span.Start, span.Length);
                var to = after[span.Start..^tail.Length];
                bool splitName = from.Split(' ') is [var left, var right] &&
                    left.Length >= 2 && right.Length >= 2 && left.All(char.IsAsciiLetter) &&
                    right.All(char.IsAsciiLetter) && to.All(char.IsAsciiLetter) && to.Skip(1).Any(char.IsAsciiLetterUpper);
                if ((Revision.IsTerm(from) || splitName) && Revision.IsTerm(to) && to.Length <= 24 &&
                    TryPair(new(from, to)) is { } proposal) return proposal;
            }
        }
        // Recover the original heard word before proposing a second, ineffective
        // rule for the already formatted result. Require one unique occurrence.
        foreach (var rule in prefs.Words)
        {
            var word = rule.Written.Trim();
            if (word.Length is < 2 or > 24 || !Revision.IsTerm(word) ||
                !raw.Contains(rule.Heard, StringComparison.OrdinalIgnoreCase)) continue;
            int pos = before.IndexOf(word, StringComparison.Ordinal);
            int length = after.Length - before.Length + word.Length;
            if (pos < 0 || length is < 1 or > 24 || before.LastIndexOf(word, StringComparison.Ordinal) != pos ||
                !before.AsSpan(0, pos).SequenceEqual(after.AsSpan(0, pos)) ||
                !before.AsSpan(pos + word.Length).SequenceEqual(after.AsSpan(pos + length))) continue;
            var replacement = after.Substring(pos, length);
            if (Revision.IsTerm(replacement) && TryPair(new(rule.Heard, replacement)) is { } update) return update;
        }
        var pair = Revision.Suggest(before, after);
        if (pair == null) return null;
        if (TryPair(pair) is { } direct) return direct;
        var source = new Writing([], false).Format(raw, style, prefs.CleanSpeech);
        var original = Revision.Suggest(source, after);
        return original is null || original == pair ? null : TryPair(original);

        bool Reproduces(Preferences settings) =>
            settings.Compose(new Writing(settings.Words, settings.TechnicalTerms), raw, style, scene) == after;

        Learning? TryPair(WordRule item)
        {
            int index = Array.FindIndex(prefs.Words, w => w.Heard.Trim().Equals(item.Heard, StringComparison.OrdinalIgnoreCase));
            if (index < 0 && prefs.Words.Length >= Writing.MaxRules) return null;
            WordRule[] words = index < 0 ? [.. prefs.Words, item] :
                [.. prefs.Words[..index], .. prefs.Words[(index + 1)..], item];
            var next = prefs with { Words = words };
            if (!Reproduces(next)) return null;
            string verb = index >= 0 ? "更新" : "记住";
            return new($"{verb}   {item.Heard} → {item.Written}", next);
        }
    }
}
