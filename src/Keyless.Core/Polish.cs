using System.Text.RegularExpressions;

namespace Keyless.Core;

public enum Layout { Paragraphs, List, Email }

public static partial class Polish
{
    [GeneratedRegex(@"(?<=[。！？!?])")]
    private static partial Regex SentenceBreak();

    [GeneratedRegex(@"(?:^|[，,。；;、]\s*)第([一二三四五六七八九])项?[、，,：: ]*")]
    private static partial Regex Item();

    public static string? SpokenList(string body)
    {
        if (!body.StartsWith("第一", StringComparison.Ordinal)) return null;
        var items = Item().Matches(body);
        if (items.Count is < 2 or > 9 || !items.Select(m => m.Groups[1].Value[0])
            .SequenceEqual("一二三四五六七八九".Take(items.Count))) return null;

        var lines = new List<string>();
        for (int i = 0; i < items.Count; i++)
        {
            var m = items[i];
            int end = i + 1 < items.Count ? items[i + 1].Index : body.Length;
            string line = body[(m.Index + m.Length)..end].Trim();
            // Leave ordinals such as 第一天、第二天 and 第一次、第二次 alone.
            if (line.Length == 0 || m.Length == m.Groups[1].Index + 1 - m.Index &&
                "天次周年名轮章条步版页个组点期季度".Contains(line[0])) return null;
            lines.Add($"{i + 1}. {line}");
        }
        return string.Join("\n", lines);
    }

    public static string Arrange(string text, Layout layout)
    {
        var body = Revision.Correct(text.Trim());
        var lines = SentenceBreak().Split(body).Where(s => s.Length != 0).ToArray();
        if (layout == Layout.List)
        {
            if (SpokenList(body) is string list) return list;
            return string.Join("\n", lines.Select((line, i) => $"{i + 1}. {line.Trim()}"));
        }
        var paragraphs = string.Join("\n\n", lines.Chunk(3).Select(chunk => string.Join("", chunk).Trim()));
        if (layout != Layout.Email || paragraphs.Length == 0) return paragraphs;
        if (!paragraphs.StartsWith("您好", StringComparison.Ordinal) && !paragraphs.StartsWith("你好", StringComparison.Ordinal))
            paragraphs = "您好，\n\n" + paragraphs;
        return paragraphs.TrimEnd('。', '!', '！').EndsWith("谢谢", StringComparison.Ordinal)
            ? paragraphs : paragraphs + "\n\n谢谢！";
    }

    // Keep the order as well as the values. Ignore only line-initial list markers.
    [GeneratedRegex(@"(?m)^[ \t]*\d{1,2}[.、][ \t]+")]
    private static partial Regex Numbering();

    [GeneratedRegex(@"[-+]?\d+(?:[.:/]\d+)*%?|[零〇一二三四五六七八九十百千万亿两]+(?:年|月|日|号|点|时|分|元|块)|今天|明天|后天|昨天|上周|下周|周[一二三四五六日天]|上午|下午|晚上|早上|不要|不能|不可|不|别|没有|没|未|禁止|取消|[A-Za-z][A-Za-z0-9_+#]*")]
    private static partial Regex Protected();

    public static bool PreservesDetails(string source, string proposal)
    {
        static IEnumerable<string> Tokens(string text) =>
            Protected().Matches(Numbering().Replace(text, "")).Select(m => m.Value);
        return !string.IsNullOrWhiteSpace(proposal) && Tokens(source).SequenceEqual(Tokens(proposal));
    }
}
