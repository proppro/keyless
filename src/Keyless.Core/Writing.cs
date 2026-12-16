using System.Buffers;
using System.Text;
using System.Text.RegularExpressions;

namespace Keyless.Core;

public enum WritingStyle { Verbatim, Natural, Chat }

public sealed record WordRule(string Heard, string Written);

public sealed partial class Writing
{
    public const int MaxRules = 200;
    private readonly Dictionary<string, WordRule> _rules = new(StringComparer.OrdinalIgnoreCase);
    private readonly int[] _lengths;
    private readonly SearchValues<string>? _terms;

    public Writing(IEnumerable<WordRule> rules, bool technicalTerms = false)
    {
        if (rules.TryGetNonEnumeratedCount(out int count))
            _rules.EnsureCapacity(Math.Min(MaxRules, count));
        foreach (var rule in rules)
        {
            if (rule is null || string.IsNullOrWhiteSpace(rule.Heard) || string.IsNullOrWhiteSpace(rule.Written))
                throw new ArgumentException("请填写听到的词和希望写出的词。");
            if (HasControl(rule.Heard) || HasControl(rule.Written))
                throw new ArgumentException("每个词条只能写一行。");
            var heard = rule.Heard.Trim();
            var written = rule.Written.Trim();
            var item = heard == rule.Heard && written == rule.Written ? rule : new WordRule(heard, written);
            if (item.Heard.Length > 64 || item.Written.Length > 128)
                throw new ArgumentException("原词最多 64 个字符，写法最多 128 个字符。");
            if (!_rules.TryAdd(item.Heard, item))
                throw new ArgumentException($"「{item.Heard}」已经有写法了。");
            if (_rules.Count > MaxRules) throw new ArgumentException($"最多保存 {MaxRules} 个词条。");
        }
        if (technicalTerms)
        {
            foreach (var rule in TechnicalTerms)
                _rules.TryAdd(rule.Heard, rule);
        }
        if (_rules.Count == 0) { _lengths = []; return; }
        _lengths = _rules.Keys.Select(key => key.Length).Distinct().OrderDescending().ToArray();
        _terms = SearchValues.Create(_rules.Keys.ToArray(), StringComparison.OrdinalIgnoreCase);
    }

    private static readonly WordRule[] TechnicalTerms =
    [
        new("吉特哈布", "GitHub"), new("git hub", "GitHub"), new("github", "GitHub"),
        new("codex", "Codex"), new("code x", "Codex"), new("扣德克斯", "Codex"),
        new("api", "API"), new("a p i", "API"), new("诶皮艾", "API"),
        new("chat gpt", "ChatGPT"), new("chatgpt", "ChatGPT"), new("open ai", "OpenAI"),
        new("openai", "OpenAI"), new("vs code", "VS Code"), new("vscode", "VS Code")
    ];

    private static readonly HashSet<WordRule> BuiltIns = new(TechnicalTerms, ReferenceEqualityComparer.Instance);

    private static bool HasControl(string value)
    {
        foreach (char c in value)
            if (char.IsControl(c)) return true;
        return false;
    }

    public string Format(string transcript, WritingStyle style)
    {
        var text = transcript.Trim();
        if (style == WritingStyle.Verbatim || text.Length == 0) return text;

        // Only remove a filler when it is a whole clause. Preserve answers like “嗯。”.
        if (text.AsSpan().ContainsAny('嗯', '呃'))
        {
            var cleaned = Filler().Replace(text, "$1");
            if (cleaned.Any(char.IsLetterOrDigit)) text = cleaned.Trim();
        }
        if (style == WritingStyle.Chat && text.EndsWith('。') && text.Length > 1)
            text = text[..^1];
        return ReplaceWords(text);
    }

    // Literal, left-to-right, longest match. A replacement is never interpreted as another rule.
    private string ReplaceWords(string input)
    {
        if (_terms is null) return input;
        var lookup = _rules.GetAlternateLookup<ReadOnlySpan<char>>();
        StringBuilder? output = null;
        int pending = 0;
        for (int pos = 0; pos < input.Length;)
        {
            // Skip unchanged runs in one search. Only resolve priority and boundaries at a candidate.
            int skip = input.AsSpan(pos).IndexOfAny(_terms);
            if (skip < 0) break;
            pos += skip;
            WordRule? match = null;
            foreach (int length in _lengths)
            {
                if (length > input.Length - pos || !lookup.TryGetValue(input.AsSpan(pos, length), out var rule)) continue;
                int end = pos + length;
                if (pos > 0 && InWord(rule.Heard[0]) && InWord(input[pos - 1])) continue;
                if (end < input.Length && InWord(rule.Heard[^1]) && InWord(input[end])) continue;
                // Do not change URLs, file names, addresses or qualified identifiers.
                if (BuiltIns.Contains(rule) && IsIdentifier(input, pos, end)) continue;
                match = rule;
                break;
            }

            if (match is null)
            {
                pos++;
                continue;
            }
            output ??= new StringBuilder(input.Length);
            output.Append(input, pending, pos - pending).Append(match.Written);
            pos += match.Heard.Length;
            pending = pos;
        }
        return output is null ? input : output.Append(input, pending, input.Length - pending).ToString();
    }

    private static bool IsIdentifier(string input, int start, int end) =>
        start > 0 && "./@\\-".Contains(input[start - 1]) ||
        end < input.Length && ("/@\\-".Contains(input[end]) ||
            input[end] == '.' && end + 1 < input.Length && InWord(input[end + 1]));

    private static bool InWord(char c) => char.IsAsciiLetterOrDigit(c) || c == '_';

    [GeneratedRegex(@"(^|[，,。！？!?]\s*)(?:[嗯呃]+[，,、]\s*)+", RegexOptions.NonBacktracking)]
    private static partial Regex Filler();
}
