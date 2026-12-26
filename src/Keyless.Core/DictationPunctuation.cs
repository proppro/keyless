using System.Buffers;
using System.Text;
using System.Text.RegularExpressions;

namespace Keyless.Core;

/// <summary>Reconnect a dependent clause after a pause. Do not re-punctuate code or English prose.</summary>
public static partial class DictationPunctuation
{
    [GeneratedRegex(@"(并且|而且|但是|可是|不过|还因为|因为|所以|然后|接着|如果|或者|以及|比如说|例如|也就是说|还有就是|我希望|我想说的是|我(?:认为|觉得|感觉)(?:他俩|他们|它们|这两个|这两种|这个功能)?|(?:^|(?<=[，。！？]))(?:你知道|就是|就))。[ ]*(?=[一-鿿A-Za-z0-9])")]
    private static partial Regex IncompleteClause();

    [GeneratedRegex(@"((?:如果|假如|只要|因为|虽然|即使|既然)[^。，！？；\r\n]{2,28})。[ ]*(?=那么|那就|就|也|但|所以|因此|它|他|我们|我会|你|应该|可以|需要)")]
    private static partial Regex DependentClause();

    private const string Questions = "为什么|是不是|能不能|有没有|会不会|该怎么";
    private static readonly SearchValues<string> QuestionWords = SearchValues.Create(Questions.Split('|'), StringComparison.Ordinal);

    [GeneratedRegex(@"(?:^|(?<=[。！？\n]))((?:那|那么|请问|所以|还有|到底|你|我|现在|它|这|我们|你们|我这|这样){0,3}(?:" + Questions + @")[^。！？\n]{1,65})。")]
    private static partial Regex Interrogative();

    [GeneratedRegex(@"(?<=[一-鿿]),[ ]*(?=[一-鿿])")]
    private static partial Regex ChineseComma();

    [GeneratedRegex(@"(?<=[一-鿿])[.?!](?=\z|[一-鿿])")]
    private static partial Regex ChineseStop();

    [GeneratedRegex(@"(?<=[一-鿿])(吗|好不好|对不对|行不行)。(?=\z|[一-鿿])")]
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
        if (text.AsSpan().ContainsAny("“”「」\"")) return text;
        if (text.Contains('/') || text.Contains('@') || text.Contains('\\') || text.Contains('`')) return text;
        if (text.Contains(',')) text = ChineseComma().Replace(text, "，");
        if (text.AsSpan().ContainsAny('.', '?', '!'))
            text = ChineseStop().Replace(text, m => m.Value switch { "?" => "？", "!" => "！", _ => "。" });
        if (!text.Contains('。')) return text;
        // A trailing full stop has no following clause to reconnect.
        if (text.AsSpan(0, text.Length - 1).Contains('。'))
        {
            text = IncompleteClause().Replace(text, m => m.Groups[1].Value +
                (m.Groups[1].Value == "我想说的是" ? "，" : ""));
            text = DependentClause().Replace(text, "$1，");
        }
        if (text.AsSpan().ContainsAny('吗', '不')) text = Question().Replace(text, "$1？");
        return text.AsSpan().ContainsAny(QuestionWords) ? Interrogative().Replace(text, "$1？") : text;
    }
}
