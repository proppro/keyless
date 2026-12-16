using System.Text;
using System.Text.RegularExpressions;

namespace Keyless.Core;

public enum WritingStyle { Verbatim, Natural, Chat }

public sealed record WordRule(string Heard, string Written);

public sealed partial class Writing
{
    public const int MaxRules = 200;
    private readonly WordRule[] _rules;

    public Writing(IEnumerable<WordRule> rules)
    {
        var found = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var clean = new List<WordRule>();
        foreach (var rule in rules)
        {
            if (rule is null || string.IsNullOrWhiteSpace(rule.Heard) || string.IsNullOrWhiteSpace(rule.Written))
                throw new ArgumentException("请填写听到的词和希望写出的词。");
            if (rule.Heard.Any(char.IsControl) || rule.Written.Any(char.IsControl))
                throw new ArgumentException("每个词条只能写一行。");
            var item = new WordRule(rule.Heard.Trim(), rule.Written.Trim());
            if (item.Heard.Length > 64 || item.Written.Length > 128)
                throw new ArgumentException("原词最多 64 个字符，写法最多 128 个字符。");
            if (!found.Add(item.Heard))
                throw new ArgumentException($"「{item.Heard}」已经有写法了。");
            clean.Add(item);
            if (clean.Count > MaxRules) throw new ArgumentException($"最多保存 {MaxRules} 个词条。");
        }
        _rules = clean.OrderByDescending(r => r.Heard.Length).ToArray();
    }

    public string Format(string transcript, WritingStyle style)
    {
        var text = transcript.Trim();
        if (style == WritingStyle.Verbatim || text.Length == 0) return text;

        // Only remove a filler when it is a whole clause. Preserve answers like “嗯。”.
        var cleaned = Filler().Replace(text, "$1");
        if (cleaned.Any(char.IsLetterOrDigit)) text = cleaned.Trim();
        if (style == WritingStyle.Chat && text.EndsWith('。') && text.Length > 1)
            text = text[..^1];
        return ReplaceWords(text);
    }

    // Literal, left-to-right, longest match. A replacement is never interpreted as another rule.
    private string ReplaceWords(string input)
    {
        if (_rules.Length == 0) return input;
        var output = new StringBuilder(input.Length);
        for (int pos = 0; pos < input.Length;)
        {
            WordRule? match = null;
            foreach (var rule in _rules)
            {
                if (!input.AsSpan(pos).StartsWith(rule.Heard, StringComparison.OrdinalIgnoreCase)) continue;
                int end = pos + rule.Heard.Length;
                if (pos > 0 && InWord(rule.Heard[0]) && InWord(input[pos - 1])) continue;
                if (end < input.Length && InWord(rule.Heard[^1]) && InWord(input[end])) continue;
                match = rule;
                break;
            }

            if (match is null)
                output.Append(input[pos++]);
            else
            {
                output.Append(match.Written);
                pos += match.Heard.Length;
            }
        }
        return output.ToString();
    }

    private static bool InWord(char c) => char.IsAsciiLetterOrDigit(c) || c == '_';

    [GeneratedRegex(@"(^|[，,。！？!?]\s*)(?:[嗯呃]+[，,、]\s*)+", RegexOptions.NonBacktracking)]
    private static partial Regex Filler();
}
