using System.Text;
using System.Text.RegularExpressions;

namespace Keyless.Core.V2;

/// <summary>
/// Zero-footprint (&lt;3ms, 0 MB model) deterministic local fallback polisher.
/// Ensures that even when cloud LLM times out, fails, or is offline, the delivered text still has:
/// 1) Local mid-sentence self-correction ("明天三点，不对，改四点开会" -> "明天四点开会"),
/// 2) Deep Chinese oral filler & stutter cleanup (preserving quotes, standalone replies & demonstratives),
/// 3) Context-gated soft-hint application ("豆包和千万哪个好" -> "豆包和千问哪个好", never touching "千万不要"),
/// 4) Spoken Chinese punctuation & interrogative question-mark repair,
/// 5) Natural paragraph breaks on long multi-topic utterances (&gt;=75 units).
/// </summary>
public static partial class LocalFallbackPolisher
{
    [GeneratedRegex(@"(?<old>(?:\d+(?:\.\d+)?|[零〇一二两三四五六七八九十百千万亿]+)(?:点|元|块|万|亿|月|号|日|年|分|秒|天|次|个|周|条|项)?)[，,\s]*(?:不对|说错了|错了)[，,\s]*(?:改成?|换成?|应该是|是)?\s*(?<new>(?:\d+(?:\.\d+)?|[零〇一二两三四五六七八九十百千万亿]+)(?:点|元|块|万|亿|月|号|日|年|分|秒|天|次|个|周|条|项)?)")]
    private static partial Regex NumberSelfCorrection();

    [GeneratedRegex(@"(?<prefix>先|再|去|发|用|改|开|关|把)[^，,。！？\n]{1,6}[，,\s]*(?:不对|说错了|不是)[，,\s]*(?:改成?|换成?|应该是)?\s*(?=\k<prefix>[^，,。！？\n]{1,10})")]
    private static partial Regex ClauseSelfCorrection();

    [GeneratedRegex(@"\A(?:(?:嗯+|呃+|啊+|哦+|那个|就是说|然后呢|其实吧|怎么说呢|那个啥|反正就是|对吧)[，,、\s]+)+")]
    private static partial Regex LeadingSpokenFiller();

    [GeneratedRegex(@"([，,。！？；])\s*(?:(?:嗯+|呃+|啊+|哦+|那个|就是说|然后呢|其实吧|怎么说呢|那个啥|对吧|你知道吧|反正就是|基本上来说)[，,、\s]+)+(?=\S)")]
    private static partial Regex MidSentenceFiller();

    [GeneratedRegex(@"[，,]\s*(?:对吧|你知道吧|怎么说呢|然后呢|就是说|其实吧)(?=[。！？!?]?$)")]
    private static partial Regex TrailingSpokenTag();

    [GeneratedRegex(@"[，,]{2,}")]
    private static partial Regex DuplicateComma();

    [GeneratedRegex(@"。{2,}")]
    private static partial Regex DuplicatePeriod();

    [GeneratedRegex(@"[，,]([。！？])")]
    private static partial Regex CommaBeforeEnd();

    [GeneratedRegex(@"(?:吗|呢|好不好|对不对|行不行|是不是|能不能|有没有|哪个好|哪一个|怎么样|怎么回事)[。]?$")]
    private static partial Regex SpokenQuestionEnding();

    [GeneratedRegex(@"(?:不知道|不确定|不清楚|没搞懂|不管|无论)[^，。！？]*$")]
    private static partial Regex IndirectStatement();

    [GeneratedRegex(@"(?<=[。！？])(?=(?:另外|还有就是|还有一点|再说一下|顺便说一下|除此之外|第二点|第三点|另一方面))")]
    private static partial Regex TopicParagraphBreak();

    public static string Polish(
        string input,
        MatchedHint[]? matchedHints = null,
        bool omitEndingPeriod = false,
        bool allowNaturalParagraphs = false)
    {
        if (string.IsNullOrWhiteSpace(input)) return input;
        string text = input.Trim();

        // Never structurally rewrite code blocks or quoted/URL literals
        bool hasProtectedLiteral = text.Contains("```", StringComparison.Ordinal) ||
            text.Contains("://", StringComparison.Ordinal) ||
            text.AsSpan().ContainsAny("`“”「」\"");

        if (!hasProtectedLiteral)
        {
            text = ResolveSelfCorrection(text);
            text = CleanOralFillers(text);
        }

        // Apply already context-gated soft hints (e.g. 千万 -> 千问 in AI context, guarded against 千万不要/一千万)
        if (matchedHints is { Length: > 0 })
            text = ApplyMatchedHints(text, matchedHints);

        if (!hasProtectedLiteral)
        {
            text = RepairPunctuation(text);
            if (allowNaturalParagraphs && !text.Contains('\n'))
                text = SplitLocalParagraphs(text);
        }

        if (omitEndingPeriod && text.Length > 1 && text.EndsWith('。') && !text.Contains('\n'))
            text = text[..^1];

        return text;
    }

    internal static string ResolveSelfCorrection(string text)
    {
        if (!text.Contains("不对", StringComparison.Ordinal) &&
            !text.Contains("说错了", StringComparison.Ordinal) &&
            !text.Contains("错了", StringComparison.Ordinal) &&
            !text.Contains("不是", StringComparison.Ordinal))
            return text;

        string result = NumberSelfCorrection().Replace(text, m => m.Groups["new"].Value);
        result = ClauseSelfCorrection().Replace(result, "");
        return result;
    }

    internal static string CleanOralFillers(string text)
    {
        string orig = text;
        string cleaned = SpokenText.Clean(text);

        // Clean leading spoken filler only when substantial content remains
        string withoutLead = LeadingSpokenFiller().Replace(cleaned, "");
        if (withoutLead.Length >= 2 && withoutLead.Any(char.IsLetterOrDigit))
            cleaned = withoutLead;

        string withoutMid = MidSentenceFiller().Replace(cleaned, "$1");
        if (withoutMid.Any(char.IsLetterOrDigit))
            cleaned = withoutMid;

        string withoutTail = TrailingSpokenTag().Replace(cleaned, "");
        if (withoutTail.Length >= 2 && withoutTail.Any(char.IsLetterOrDigit))
            cleaned = withoutTail;

        cleaned = DuplicateComma().Replace(cleaned, "，");
        cleaned = DuplicatePeriod().Replace(cleaned, "。");
        cleaned = CommaBeforeEnd().Replace(cleaned, "$1");
        cleaned = cleaned.TrimStart('，', ',', '、', ' ');

        return cleaned.Any(char.IsLetterOrDigit) ? cleaned : orig;
    }

    internal static string ApplyMatchedHints(string text, MatchedHint[] hints)
    {
        string result = text;
        foreach (var hint in hints.OrderByDescending(h => h.Heard.Length))
        {
            if (string.IsNullOrEmpty(hint.Heard) || string.IsNullOrEmpty(hint.Written)) continue;
            if (result.Contains(hint.Heard, StringComparison.OrdinalIgnoreCase))
                result = result.Replace(hint.Heard, hint.Written, StringComparison.OrdinalIgnoreCase);
        }
        return result;
    }

    internal static string RepairPunctuation(string text)
    {
        string result = DictationPunctuation.Repair(text);
        if (result.Length >= 4 &&
            !result.EndsWith('？') && !result.EndsWith('?') && !result.EndsWith('！') && !result.EndsWith('!') &&
            SpokenQuestionEnding().IsMatch(result) &&
            !IndirectStatement().IsMatch(result))
        {
            result = result.TrimEnd('。') + "？";
        }
        return result;
    }

    internal static string SplitLocalParagraphs(string text)
    {
        if (text.Length < 60) return text;
        var matches = TopicParagraphBreak().Matches(text);
        if (matches.Count == 0) return text;

        var sb = new StringBuilder(text.Length + matches.Count * 2);
        int last = 0;
        foreach (Match m in matches)
        {
            if (m.Index - last >= 20 && text.Length - m.Index >= 16)
            {
                sb.Append(text, last, m.Index - last);
                sb.Append("\n\n");
                last = m.Index;
            }
        }
        if (last == 0) return text;
        sb.Append(text, last, text.Length - last);
        return sb.ToString();
    }
}
