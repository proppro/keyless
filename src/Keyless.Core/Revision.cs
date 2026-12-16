using System.Text.Json;
using System.Text.RegularExpressions;

namespace Keyless.Core;

public static partial class Revision
{
    // A single short substitution only. Never infer a deletion, sentence or number.
    public static WordRule? Suggest(string before, string after)
    {
        if (before.Length > 8192 || after.Length > 8192) return null;
        int start = before.AsSpan().CommonPrefixLength(after);
        int a = before.Length, b = after.Length;
        while (a > start && b > start && before[a - 1] == after[b - 1]) { a--; b--; }
        if (a == start || b == start) return null;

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
        static bool Term(string text) => text.Any(char.IsLetter)
            && text.All(c => char.IsLetter(c) || c is '+' or '#');
        if (!Term(old) || !Term(next)) return null;
        if (start > 0 && char.IsDigit(before[start - 1]) || a < before.Length && char.IsDigit(before[a])) return null;
        if (!expanded && !old.Equals(next, StringComparison.OrdinalIgnoreCase) && old.Any(next.Contains)) return null;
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

    // Deliberately restricted to relative days in complete clauses. Preview only.
    [GeneratedRegex(@"(^|[，,。！？!?]\s*)(今天|明天|后天|周[一二三四五六日天])\s*[，,]\s*(?:呃不|不对|不是)\s*[，,]\s*(?:是)?(今天|明天|后天|周[一二三四五六日天])(?=[，,。！？!?]|$)")]
    private static partial Regex Correction();

    public static string Correct(string text) => Correction().Replace(text, "$1$3");
}
