using System.Text.RegularExpressions;

namespace Keyless.Core;

// Resolve each occurrence separately: "修复 Killers 的代码，播放 The Killers 的歌".
public sealed partial record NameCorrection(string Text, WordRule[] Applied, WordRule? Review)
{
    private static readonly string[] Products = ["Keyless", "Codex", "Antigravity", "Gemini", "GitHub"];
    internal static bool BuiltIn(string name) => Products.Contains(name);
    internal static bool Contextual(VocabularyEntry e) =>
        !e.Heard.Equals(e.Written, StringComparison.OrdinalIgnoreCase) &&
        (e.Written == "Keyless" || e.Heard.All(char.IsAsciiLetter)) && NameSounds.Similar(e.Heard, e.Written);

    [GeneratedRegex(@"(?i)(?<![a-z])the\s+killers(?![a-z])|\b(serial|murder|murderers?|band|album|music|song|concert|singer|movie|lyrics?|film|game|detective|police|crime|killer)\b|乐队|乐团|音乐|歌曲|专辑|演唱|歌手|播放|歌词|听歌|听了|电影|影视|剧情|游戏|杀手|杀人|凶手|犯罪|连环|谋杀|嫌犯|警察|拼写|原样|误识别|误听|听成|识别成|识别为|替换成|替换为|写成|翻译|不要改|不要替换|单词|字母")]
    private static partial Regex LiteralContext();

    [GeneratedRegex(@"(?i)\b(code|repo|repository|github|release|commit|branch|project|api|ui|frontend|backend|build|deploy|dictation)\b|代码|软件|开发|仓库|前端|后端|客户端|听写|转写|语音输入|识别率|热词|词库|快捷键|发行版|编译|项目|安装包|部署|程序|修复|打包|源码|兼容性|界面|应用|版本|模型|提示词")]
    private static partial Regex TechnicalContext();

    [GeneratedRegex(@"优化|改进|更新|升级|运行|打开|启动|测试|调试|修改|提交|安装|支持|继续做|维护|重构")]
    private static partial Regex WorkAction();

    internal static NameCorrection Resolve(string text, AppContextInfo context, string[] recent,
        VocabularyEntry[] eligible, VocabularyEntry[] entries, WordRule[] manual, PersonalNote[] notes)
    {
        if (text.Length > 2048 || PersonalAI.Sensitive(text) || text.Contains('`')) return new(text, [], null);
        bool developer = (context.Domains & Domain.Development) != 0;
        List<WordRule> applied = [];
        WordRule? review = null;
        var candidates = Products.Concat(eligible.Where(e => e.Written.Any(char.IsAsciiLetterUpper))
            .Select(e => e.Written)).Distinct().ToLookup(NameSounds.Key);
        string result = NameSounds.Tokens().Replace(text, match =>
        {
            string source = match.Value;
            var key = NameSounds.Key(source);
            if (key.Length < 5 || !candidates.Contains(key)) return source;
            var names = candidates[key].ToArray();
            if (names.Length != 1 || names[0].Equals(source, StringComparison.OrdinalIgnoreCase)) return source;
            string target = names[0];
            if (NameSounds.ManualOverride(source, manual, notes) ||
                entries.Any(e => source.Equals(e.Heard, StringComparison.OrdinalIgnoreCase) &&
                    (e.Suppressed && e.Written == target || e.Confirmed && e.Written != target))) return source;

            int start = match.Index, end = start + source.Length;
            if (start > 0 && "\"'“‘《".Contains(text[start - 1]) || end < text.Length && "\"'”’》".Contains(text[end])) return source;
            const string breaks = "，。；！？,;!?、\r\n";
            int left = start, right = end;
            while (left > 0 && start - left < 48 && !breaks.Contains(text[left - 1])) left--;
            while (right < text.Length && right - end < 48 && !breaks.Contains(text[right])) right++;
            var clause = text[left..right];
            if (LiteralContext().IsMatch(clause)) return source;
            bool project = recent.Contains(target, StringComparer.OrdinalIgnoreCase);
            bool learned = eligible.Any(e => e.Written == target && e.Heard.Equals(source, StringComparison.OrdinalIgnoreCase));
            bool technical = TechnicalContext().IsMatch(clause);
            bool action = WorkAction().IsMatch(clause);
            bool known = project || learned;
            if (technical || developer && action && (known || target == "Keyless") ||
                known && developer && clause.Trim().Equals(source, StringComparison.OrdinalIgnoreCase))
            {
                applied.Add(new(source, target));
                return target;
            }
            // Private candidates must never be sent just because they sound similar.
            if (review == null && BuiltIn(target) && action && (context.CanLearn || known) &&
                text.IndexOf(source, StringComparison.OrdinalIgnoreCase) == text.LastIndexOf(source, StringComparison.OrdinalIgnoreCase))
                review = new(source, target);
            return source;
        });
        return new(result, applied.Distinct().ToArray(), review);
    }

    public string[] ProtectedNames(string draft, WordRule[] rules) =>
        Products.Concat(Applied.Select(p => p.Written)).Concat(rules.Select(p => p.Written))
            .Distinct().Where(s => draft.Contains(s, StringComparison.Ordinal)).Take(20).ToArray();

    // Only one proposed substitution can be accepted. The original safety checks
    // still apply to everything else, including negation, identifiers and numbers.
    public bool Accept(string draft, string next, bool layout, string[] names)
    {
        bool Safe(string original) => layout ? PersonalAI.SafeLayout(original, next) : PersonalAI.SafeToInsert(original, next);
        if (Safe(draft)) return names.All(s => draft.AsSpan().Count(s) == next.AsSpan().Count(s));
        if (Review is not { } pair || draft.AsSpan().Count(pair.Heard) != 1 ||
            next.AsSpan().Count(pair.Written) != draft.AsSpan().Count(pair.Written) + 1) return false;
        string corrected = draft.Replace(pair.Heard, pair.Written, StringComparison.Ordinal);
        return names.All(s => corrected.AsSpan().Count(s) == next.AsSpan().Count(s)) && Safe(corrected);
    }
}

public sealed partial record SharedVocabulary
{
    // These weights are per-request hints, never persisted in user settings.
    public Dictionary<string, int> SpeechWeights(AppContextInfo app, DateTimeOffset now)
    {
        var result = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        if (app.Domains.HasFlag(Domain.Development))
        {
            result["Keyless"] = 4;
            result["Codex"] = 3;
            result["GitHub"] = 3;
        }
        if (!Enabled || !ShareHotwords || !app.CanLearn) return result;
        var recent = RecentProjects(now);
        foreach (var name in Hotwords(app, now))
        {
            var related = Entries.Where(e => !e.Suppressed && e.Written == name);
            bool strong = related.Any(e => recent.Contains(name) || recent.Intersect(e.Projects).Any() ||
                e.Uses >= 6 || e.Corrections >= 4 || now - e.Last <= TimeSpan.FromDays(7));
            result[name] = Math.Max(result.GetValueOrDefault(name), strong ? 4 : 3);
        }
        return result;
    }

    public NameCorrection ResolveNames(AppContextInfo app, string text, DateTimeOffset now,
        WordRule[] manual, PersonalNote[] notes)
    {
        bool personal = Enabled && app.CanLearn && DictationChange.Eligible(text);
        var recent = personal && Projects(text, notes).Length == 0 ? RecentProjects(now) : [];
        var eligible = personal ? Rank(app, text, now, notes, true).Take(48).ToArray() : [];
        return NameCorrection.Resolve(text, app, recent, eligible, personal ? Entries : [], manual, notes);
    }
}
