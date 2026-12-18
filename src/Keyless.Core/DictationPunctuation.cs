using System.Text;
using System.Text.RegularExpressions;

namespace Keyless.Core;

/// <summary>Reconnect a dependent clause after a pause. Do not re-punctuate code or English prose.</summary>
public static partial class DictationPunctuation
{
    [GeneratedRegex(@"(^|[，。！？]\s*)(然后|接着|所以|但是|因为|如果|我觉得|我想说的是|你知道)。[ ]*(?=[一-鿿A-Za-z])")]
    private static partial Regex IncompleteClause();

    [GeneratedRegex(@"(?<=[一-鿿]),[ ]*(?=[一-鿿])")]
    private static partial Regex ChineseComma();

    [GeneratedRegex(@"(?<=[一-鿿])[.?!](?=\z|[一-鿿])")]
    private static partial Regex ChineseStop();

    [GeneratedRegex(@"(?<=[一-鿿])吗。(?=\z|[一-鿿])")]
    private static partial Regex Question();

    [GeneratedRegex(@"(?<=[A-Za-z0-9])[ ，。]*[，。][ ，。]*(?=[A-Za-z0-9])|(?<=[零〇一二两三四五六七八九十百千万亿])[ ，。]*[，。][ ，。]*(?=[零〇一二两三四五六七八九十百千万亿])")]
    private static partial Regex SeparatedValues();

    // The punctuation model may remove spaces, split names or normalize words.
    // Align against the original and copy only punctuation at safe boundaries.
    public static string Restore(string raw, Func<string, string> predict)
    {
        if (raw.Length is < 5 or > 512 || !raw.Any(IsHan) ||
            raw.Any(c => !IsHan(c) && !char.IsAsciiLetterOrDigit(c) && !" ，。".Contains(c))) return raw;
        if (raw.StartsWith("第一", StringComparison.Ordinal) || raw.Contains("不对") ||
            raw.Contains("呃不") || raw.Contains("说错了") || raw.Contains("应该是")) return raw;

        string text = Repair(raw);
        int stops = raw.Count(c => c == '。');
        if (stops > 0 && (stops < 3 || text.Length > stops * 9)) return text;
        // Preserve existing commas unless the recognizer produced a series of short fragments.
        if (stops == 0 && text.Contains('，')) return text;
        // Never turn “12。34” into “1234”, or “不。要…” into “不要…”.
        if (text.AsSpan().ContainsAny("不没别无未禁") || SeparatedValues().IsMatch(text)) return text;
        string input = text.Replace("。", "").Replace("，", "");
        string predicted = predict(input).Replace(" ", "");
        var result = new StringBuilder(input.Length + 8);
        int pos = 0;
        for (int i = 0; i < input.Length; i++)
        {
            char ch = input[i];
            result.Append(ch);
            if (ch == ' ') continue;
            if (pos >= predicted.Length || predicted[pos++] != ch) return text;
            if (pos >= predicted.Length || !"，。？、".Contains(predicted[pos])) continue;
            char mark = predicted[pos++];
            var next = input.AsSpan(i + 1).TrimStart();
            if (!next.IsEmpty && !IsHan(ch) && !IsHan(next[0])) return text;
            if (next.IsEmpty && mark is '，' or '、') return text;
            result.Append(mark);
        }
        return pos == predicted.Length && result.Length > input.Length ? result.ToString() : text;
    }

    private static bool IsHan(char c) => c is >= '一' and <= '鿿';

    public static string Repair(string text)
    {
        if (text.Contains('/') || text.Contains('@') || text.Contains('\\') || text.Contains('`')) return text;
        if (text.Contains(',')) text = ChineseComma().Replace(text, "，");
        if (text.AsSpan().ContainsAny('.', '?', '!'))
            text = ChineseStop().Replace(text, m => m.Value switch { "?" => "？", "!" => "！", _ => "。" });
        if (!text.Contains('。')) return text;
        text = IncompleteClause().Replace(text, m => m.Groups[1].Value + m.Groups[2].Value +
            (m.Groups[2].Value == "我想说的是" ? "，" : ""));
        return Question().Replace(text, "吗？");
    }
}
