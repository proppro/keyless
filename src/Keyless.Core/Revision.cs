using System.Text.Json;
using System.Text.RegularExpressions;

namespace Keyless.Core;

public static partial class Revision
{
    internal static bool IsTerm(string text) => text.Any(char.IsLetter) &&
        text.All(c => char.IsLetter(c) || c is '+' or '#');

    // A single short substitution only. Never infer a deletion, sentence or number.
    public static WordRule? Suggest(string before, string after)
    {
        if (before.Length > 8192 || after.Length > 8192) return null;
        int start = before.AsSpan().CommonPrefixLength(after);
        int a = before.Length, b = after.Length;
        while (a > start && b > start && before[a - 1] == after[b - 1]) { a--; b--; }
        // Joining two English tokens ("Cloud Nest" → "CloudNest") is a spelling edit.
        // No other deletion or insertion is eligible.
        if (a == start || b == start)
        {
            if (b != start || a != start + 1 || before[start] != ' ' || start == 0 ||
                a == before.Length || !char.IsAsciiLetter(before[start - 1]) ||
                !char.IsAsciiLetter(before[a])) return null;
            int left = start;
            while (left > 0 && char.IsAsciiLetter(before[left - 1])) left--;
            while (a < before.Length && char.IsAsciiLetter(before[a])) a++;
            var words = before[left..a];
            string joined = after[left..(a - 1)];
            return words.Length <= 16 && joined.Skip(1).Any(char.IsAsciiLetterUpper)
                ? new(words, joined) : null;
        }

        // Include unchanged parts of a Latin word (e.g. github → GitHub).
        static bool Latin(char c) => char.IsAsciiLetter(c) || c is '+' or '#' or '_';
        while (start > 0 && Latin(before[start - 1]) && (Latin(before[start]) || Latin(after[start]))) start--;
        while (a < before.Length && Latin(before[a]) && (Latin(before[a - 1]) || Latin(after[b - 1]))) { a++; b++; }
        // Avoid global single-character rules like 件 → 键. Expand only a short,
        // isolated token. Longer unsegmented Chinese sentences are ambiguous.
        bool expanded = false;
        if (a - start == 1 && !Latin(before[start]))
        {
            if (before.IndexOf(before[start]) != before.LastIndexOf(before[start])) return null;
            while (start > 0 && char.IsLetter(before[start - 1])) start--;
            while (a < before.Length && char.IsLetter(before[a])) { a++; b++; }
            if (a - start is < 2 or > 4) return null;
            expanded = true;
        }
        if (a - start > 16 || b - start > 24) return null;
        var old = before[start..a];
        var next = after[start..b];
        if (!IsTerm(old) || !IsTerm(next)) return null;
        if (start > 0 && char.IsDigit(before[start - 1]) || a < before.Length && char.IsDigit(before[a])) return null;
        // Two Latin spellings can share letters within the same token.
        if (!expanded && !old.All(Latin) && !old.Equals(next, StringComparison.OrdinalIgnoreCase)
            && old.Any(next.Contains)) return null;
        if (before.IndexOf(old, StringComparison.OrdinalIgnoreCase) != before.LastIndexOf(old, StringComparison.OrdinalIgnoreCase))
            return null;
        return new(old, next);
    }

    public static WordRule[] Import(IEnumerable<WordRule> current, byte[] data)
    {
        if (data.Length > 512 * 1024) throw new ArgumentException("词典文件过大。");
        var incoming = JsonSerializer.Deserialize<WordRule[]>(data) ?? throw new JsonException();
        _ = new Writing(incoming);
        var merged = current.Concat(incoming.Select(r => new WordRule(r.Heard.Trim(), r.Written.Trim()))).Distinct().ToArray();
        _ = new Writing(merged);
        return merged;
    }

    // Only correct dates when both sides describe the same activity. Keep the full
    // source accessible and require review before it leaves the app.
    private const string Day = @"(?:大后天|今天|明天|后天|(?:这|本|下下|下)?(?:周|星期)[一二三四五六日天])";
    private const string Action = @"(?:开会|见面|出发|再去|过去|提交|发布|交付|见|去|来)?";

    [GeneratedRegex(@"(^|[，,。！？!?]\s*)(我们|咱们|我|定在|改到|安排在)?(" + Day + ")(" + Action +
        @")\s*[，,]?\s*(?:呃不|不对|说错了|应该是|不是(?=\s*[，,]))\s*[，,]?\s*(?:是|改成|改到)?(" + Day + ")(" + Action +
        @")(?=[，,。！？!?]|$)")]
    private static partial Regex Correction();

    // Require a sentence boundary, an explicit retraction and a clock time on both sides.
    // Do not reinterpret negations, quantities, decimals or a different second activity.
    private const string Hour = @"(?:[01]?[0-9]|2[0-3]|二十[一二三]?|十[一二三四五六七八九]?|[一二三四五六七八九两零])点(?:半|(?:[0-5]?[0-9]|[一二三四五]?十[一二三四五六七八九]?|[一二三四五六七八九])分)?";

    [GeneratedRegex(@"(?<lead>(?:^|[，,。！？!?] *)((?:我们|咱们|我)?(?:定在|改到|安排在)?)" + Day +
        @"?(?:凌晨|早上|上午|中午|下午|晚上)?)" + Hour +
        @" *[，,]? *(?:说错了|不对|呃不) *[，,]? *(?:是|改成|改到)?(?<time>" + Hour +
        @")(?=(?:开会|见面|出发|提交|发布|交付|见)?(?:[，,。！？!?]|$))")]
    private static partial Regex TimeCorrection();

    public static string Correct(string text) => Correction().Replace(
        TimeCorrection().Replace(text, "${lead}${time}"), m =>
    {
        string first = m.Groups[4].Value, last = m.Groups[6].Value;
        if (first.Length > 0 && last.Length > 0 && first != last) return m.Value;
        return m.Groups[1].Value + m.Groups[2].Value + m.Groups[5].Value + (last.Length == 0 ? first : last);
    });
}
