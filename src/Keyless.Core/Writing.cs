using System.Buffers;
using System.Text;
using System.Text.RegularExpressions;

namespace Keyless.Core;

public enum WritingStyle { Verbatim, Natural, Chat }

public sealed record WordRule(string Heard, string Written);

public sealed partial class Writing
{
    public const int MaxRules = 200;
    private readonly Dictionary<string, WordRule> _rules;
    private readonly int[] _lengths;
    private readonly SearchValues<string>? _terms;
    private readonly HashSet<WordRule> _contextual = new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<WordRule> _generated = new(ReferenceEqualityComparer.Instance);

    // Preferences must validate every rule, but should not build a multi-pattern
    // search index every time a setting is loaded or saved.
    internal static Dictionary<string, WordRule> ValidateRules(IEnumerable<WordRule> rules)
    {
        var validated = new Dictionary<string, WordRule>(StringComparer.OrdinalIgnoreCase);
        if (rules.TryGetNonEnumeratedCount(out int count))
            validated.EnsureCapacity(Math.Min(MaxRules, count));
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
            if (!validated.TryAdd(item.Heard, item))
                throw new ArgumentException($"「{item.Heard}」已经有写法了。");
            if (validated.Count > MaxRules) throw new ArgumentException($"最多保存 {MaxRules} 个词条。");
        }
        return validated;
    }

    public Writing(IEnumerable<WordRule> rules, bool technicalTerms = false)
    {
        _rules = ValidateRules(rules);
        if (technicalTerms)
        {
            // Learn casing and split pronunciations of confirmed names, without adding
            // visible dictionary entries or reinterpreting the user's replacement.
            foreach (var rule in _rules.Values.ToArray())
            {
                var name = rule.Written;
                if (name.Length is < 3 or > 32 || !name.All(char.IsAsciiLetter) ||
                    !name.Skip(1).Any(char.IsAsciiLetterUpper)) continue;
                AddVariant(name, name);
                AddVariant(CamelBoundary().Replace(name, " "), name);
                if (name.Length <= 6 && name.All(char.IsAsciiLetterUpper))
                    AddVariant(string.Join(" ", name.ToCharArray()), name);
            }
            foreach (var rule in TechnicalTerms) AddVariant(rule.Heard, rule.Written);
            foreach (var heard in new[] { "扣袋", "codeex", "koex", "扣得克斯", "扣迪克斯", "科德克斯" })
                AddVariant(heard, "Codex", contextual: true);
            foreach (var heard in new[] { "给他", "给他哈", "ge up", "ge号", "g他", "git up", "吉特哈伯", "吉塔布", "贴擦布", "贴财布", "嗯ge", "ge" })
                AddVariant(heard, "GitHub", contextual: true);
            foreach (var name in Names)
            {
                AddVariant(name, name);
                if (name.Length is >= 2 and <= 6 && name.All(char.IsAsciiLetterUpper))
                    AddVariant(string.Join(" ", name.ToCharArray()), name);
            }
        }
        if (_rules.Count == 0) { _lengths = []; return; }
        _lengths = _rules.Keys.Select(key => key.Length).Distinct().OrderDescending().ToArray();
        _terms = SearchValues.Create(_rules.Keys.ToArray(), StringComparison.OrdinalIgnoreCase);
    }

    private void AddVariant(string heard, string written, bool contextual = false)
    {
        var rule = new WordRule(heard, written);
        if (!_rules.TryAdd(heard, rule)) return;
        _generated.Add(rule);
        if (contextual) _contextual.Add(rule);
    }

    [GeneratedRegex(@"(?<=[a-z])(?=[A-Z])")]
    private static partial Regex CamelBoundary();

    private static readonly string[] Names =
    [
        "Keyless", "GitHub", "GitLab", "ChatGPT", "OpenAI", "Claude", "Antigravity", "Gemini", "DeepSeek",
        "TypeScript", "JavaScript", "Python", "PyTorch", "Docker", "Kubernetes", "PostgreSQL",
        "MySQL", "SQLite", "Redis", "Linux", "Windows", "macOS", "Android", "iOS", "iPhone",
        "iPad", "MacBook", "AirPods", "Figma", "Notion", "Slack", "PowerPoint", "Excel",
        "PDF", "PPT", "HTML", "CSS", "JSON", "SQL", "SDK", "URL", "HTTP", "HTTPS", "UI",
        "UX", "CPU", "GPU", "USB", "AI", "GPT", "LLM", "VPN", "WiFi", "README.md", "Node.js"
    ];

    private static readonly WordRule[] TechnicalTerms =
    [
        new("anti gravity", "Antigravity"), new("anti-gravity", "Antigravity"),
        new("anti grav ity", "Antigravity"), new("安提格拉维蒂", "Antigravity"),
        new("杰米尼", "Gemini"), new("吉米尼", "Gemini"), new("杰米奈", "Gemini"),
        new("gem ini", "Gemini"), new("gemi ni", "Gemini"),
        new("git。hub", "GitHub"), new("git，hub", "GitHub"), new("code。x", "Codex"),
        new("吉特哈布", "GitHub"), new("git hub", "GitHub"), new("github", "GitHub"),
        new("codex", "Codex"), new("code x", "Codex"), new("扣德克斯", "Codex"),
        new("api", "API"), new("a p i", "API"), new("诶皮艾", "API"),
        new("chat gpt", "ChatGPT"), new("chatgpt", "ChatGPT"), new("open ai", "OpenAI"),
        new("openai", "OpenAI"), new("vs code", "VS Code"), new("vscode", "VS Code"),
        new("git lab", "GitLab"), new("deep seek", "DeepSeek"), new("key less", "Keyless"),
        new("chat g p t", "ChatGPT"), new("open a i", "OpenAI"), new("v s code", "VS Code"),
        new("type script", "TypeScript"), new("java script", "JavaScript"), new("node js", "Node.js"),
        new("my sql", "MySQL"), new("power point", "PowerPoint"), new("mac os", "macOS"),
        new("i phone", "iPhone"), new("i pad", "iPad"), new("i o s", "iOS"),
        new("c plus plus", "C++"), new("c sharp", "C#"), new("c加加", "C++"),
        new("read me 点 md", "README.md"), new("readme 点 md", "README.md"),
        new("positioning 点 md", "positioning.md")
    ];

    private static bool HasControl(string value)
    {
        foreach (char c in value)
            if (char.IsControl(c)) return true;
        return false;
    }

    // A cloud transcript already includes punctuation and disfluency decisions.
    // Only apply the dictionary and English spacing, never interpret a spoken command.
    public string ApplyDictionary(string transcript, bool compact = false)
    {
        string text = ReplaceWords(transcript.Trim(), spaceTerms: !compact, cloud: true);
        return compact ? MixedSpace().Replace(text, "") : text;
    }

    // Only collapse horizontal spaces between Han characters and Latin letters.
    // Preserve English phrase spacing, decimal numbers, indentation and punctuation.
    [GeneratedRegex(@"(?<=[一-鿿]) +(?=[A-Za-z])|(?<=[A-Za-z]) +(?=[一-鿿])")]
    private static partial Regex MixedSpace();

    public string Format(string transcript, WritingStyle style, bool cleanSpeech = true, bool spaceTerms = false)
    {
        var text = transcript.Trim();
        if (style == WritingStyle.Verbatim || text.Length == 0) return text;

        // Only remove a filler when it is a whole clause. Preserve answers like “嗯。”.
        if (text.AsSpan().ContainsAny('嗯', '呃'))
        {
            var cleaned = Filler().Replace(text, "$1");
            if (cleaned.Any(char.IsLetterOrDigit)) text = cleaned.Trim();
        }
        if (cleanSpeech) text = DictationPunctuation.Repair(SpokenText.Clean(text));
        if (style == WritingStyle.Chat && text.EndsWith('。') && text.Length > 1)
            text = text[..^1];
        string formatted = ReplaceWords(text, spaceTerms);
        return cleanSpeech && _contextual.Count != 0 && formatted.Contains("上。")
            ? RepositoryPause().Replace(formatted, "$1")
            : formatted;
    }

    [GeneratedRegex(@"((?:GitHub|GitLab) ?上)。 *(?=(?:我的|你的|我们的|的)(?:仓库|项目|代码))")]
    private static partial Regex RepositoryPause();

    // Literal, left-to-right, longest match. A replacement is never interpreted as another rule.
    private string ReplaceWords(string input, bool spaceTerms, bool cloud = false)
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
                if ((cloud || _generated.Contains(rule)) && IsIdentifier(input, pos, end)) continue;
                if (_contextual.Contains(rule) && !FitsContext(rule, input, pos, end)) continue;
                match = rule;
                break;
            }

            if (match is null)
            {
                pos++;
                continue;
            }
            int next = pos + match.Heard.Length;
            bool spaced = spaceTerms && (cloud || _generated.Contains(match)) && char.IsAsciiLetter(match.Written[0]);
            bool before = spaced && pos > 0 && IsHan(input[pos - 1]);
            bool after = spaced && next < input.Length && IsHan(input[next]);
            if (!before && !after && input.AsSpan(pos, match.Heard.Length).SequenceEqual(match.Written))
            {
                pos += match.Heard.Length;
                continue;
            }
            output ??= new StringBuilder(input.Length);
            output.Append(input, pending, pos - pending);
            if (before && output.Length > 0 && output[^1] != ' ') output.Append(' ');
            output.Append(match.Written);
            if (after) output.Append(' ');
            pos += match.Heard.Length;
            pending = pos;
        }
        return output is null ? input : output.Append(input, pending, input.Length - pending).ToString();
    }

    private static bool IsHan(char c) => c is >= '一' and <= '鿿';

    // A phonetic near-match alone is not evidence. In particular, 给他 is usually a pronoun.
    private static bool FitsContext(WordRule rule, string input, int start, int end)
    {
        var left = input.AsSpan(0, start).TrimEnd();
        var right = input.AsSpan(end).TrimStart();
        if (rule.Written == "Codex")
        {
            if (!(left.EndsWith("用") || left.EndsWith("打开") || left.EndsWith("让"))) return false;
            if (right.StartsWith("来")) right = right[1..];
            return right.StartsWith("写") || right.StartsWith("检查") || right.StartsWith("生成代码") ||
                right.StartsWith("编程") || right.StartsWith("修改代码") || right.StartsWith("开发");
        }
        if (rule.Heard is "ge" or "嗯ge")
            return (left.EndsWith("查找一下") || left.EndsWith("找一下") || left.EndsWith("搜索")) &&
                (right.StartsWith("上。我的仓库") || right.StartsWith("上我的仓库") || right.StartsWith("上的仓库"));
        if (rule.Heard == "给他" || rule.Heard == "给他哈")
            return (left.EndsWith("提交到") || left.EndsWith("推送到") || left.EndsWith("上传到")) &&
                (right.StartsWith("仓库") || right.StartsWith("上的仓库"));
        return right.StartsWith("仓库") || right.StartsWith("上的仓库") ||
            right.StartsWith("上的项目") || right.StartsWith("上的代码") ||
            (left.EndsWith("提交到") || left.EndsWith("推送到")) && (right.IsEmpty || right[0] == '。');
    }

    private static bool IsIdentifier(string input, int start, int end) =>
        start > 0 && "./@\\-=?&#".Contains(input[start - 1]) ||
        end < input.Length && (input.AsSpan(end).StartsWith("://") || "/@\\-=&#".Contains(input[end]) ||
            input[end] == '.' && end + 1 < input.Length && InWord(input[end + 1]));

    private static bool InWord(char c) => char.IsAsciiLetterOrDigit(c) || c == '_';

    [GeneratedRegex(@"(^|[，,。！？!?]\s*)(?:[嗯呃]+[，,、]\s*)+", RegexOptions.NonBacktracking)]
    private static partial Regex Filler();
}
