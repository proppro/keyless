using System.Text.RegularExpressions;

namespace Keyless.Core;

[Flags]
public enum Domain { None = 0, Development = 1, AI = 2, Office = 4, Design = 8, Finance = 16 }

public readonly record struct AppContextInfo(string App, Domain Domains, Scene Scene)
{
    // Only recognized editors can produce evidence. A browser process by itself
    // cannot distinguish an editor from a messenger, login or address bar.
    public bool CanLearn => Domains != Domain.None && Scene != Scene.Chat;

    public static AppContextInfo For(string process)
    {
        var app = process.ToLowerInvariant();
        return app switch
        {
            "codex" or "antigravity" or "antigravity insiders" or "cursor" or "windsurf" =>
                new(app, Domain.Development | Domain.AI, Scene.Editor),
            "code" or "code - insiders" or "devenv" => new(app, Domain.Development, Scene.Editor),
            // Some Codex builds use ChatGPT.exe. Support both domains without guessing a package identity.
            "chatgpt" => new(app, Domain.AI | Domain.Development, Scene.General),
            "gemini" or "claude" or "deepseek" or "doubao" => new(app, Domain.AI, Scene.General),
            "winword" or "wps" or "notepad" or "notion" or "obsidian" or "powerpnt" =>
                new(app, Domain.Office, Scene.Document),
            "excel" or "et" => new(app, Domain.Office | Domain.Finance, Scene.Document),
            "figma" => new(app, Domain.Design, Scene.General),
            "wechat" or "weixin" or "qq" or "qqnt" or "wecom" or "wxwork" or "telegram" or "slack" or
            "discord" or "feishu" or "lark" or "dingtalk" or "whatsapp" => new(app, Domain.None, Scene.Chat),
            _ => new("", Domain.None, Scene.General)
        };
    }

    public string Preference => App switch
    {
        "codex" or "cursor" or "windsurf" => "保留技术标识符和指令语气",
        "antigravity" or "antigravity insiders" or "figma" => "保留组件名和设计术语",
        "notepad" => "尽量保持原文",
        "winword" or "wps" => "保留正式措辞和完整标点",
        _ => ""
    };
}

public sealed record VocabularyEntry(string Heard, string Written, int Corrections, int Uses,
    Domain Domains, string[] Apps, string[] Projects, DateTimeOffset Last)
{
    public bool Suppressed { get; init; }
    public bool Confirmed => !Suppressed && Corrections >= 3;
    public string Label => Suppressed ? "不替换" : Confirmed ? "已学习" : Corrections > 0 ? $"纠正 {Corrections}/3" : "候选";
    public string Summary => string.Join(" · ", Enum.GetValues<Domain>().Where(d => (d & Domains) != 0)
        .Select(d => d switch { Domain.Development => "开发", Domain.Office => "办公", Domain.Design => "设计",
            Domain.Finance => "财务", _ => "AI" }).Concat(Projects));
}

// Immutable snapshots. Only terms, bounded tags, counts and times survive a session.
// An occurrence never counts as a user correction, even after many repetitions.
public sealed partial record SharedVocabulary(bool Enabled, bool ShareHotwords, VocabularyEntry[] Entries)
{
    public static readonly SharedVocabulary Empty = new(false, false, []);
    private static readonly StringComparer Ignore = StringComparer.OrdinalIgnoreCase;

    [GeneratedRegex(@"(?<![a-zA-Z0-9_.-])[A-Z][a-zA-Z]{2,23}(?![a-zA-Z0-9_.-])")]
    private static partial Regex ProperNames();
    [GeneratedRegex(@"(?:项目|仓库|工程)\s*([a-zA-Z]{3,24})|([a-zA-Z]{3,24})\s*(?:项目|仓库|工程)")]
    private static partial Regex ProjectNames();

    internal static Domain Topics(string input)
    {
        bool Has(params string[] names) => names.Any(s => input.Contains(s, StringComparison.OrdinalIgnoreCase));
        Domain topic = Domain.None;
        if (Has("代码", "软件", "开发", "仓库", "提交", "GitHub", "编译", "接口", "项目", "编程")) topic |= Domain.Development;
        if (Has("模型", "智能体", "提示词", "大模型", "推理", "GPT")) topic |= Domain.AI;
        if (Has("文档", "报告", "会议", "办公", "汇报")) topic |= Domain.Office;
        if (Has("界面", "动效", "交互", "组件", "设计")) topic |= Domain.Design;
        if (Has("财务", "资产", "现金流", "预算")) topic |= Domain.Finance;
        return topic;
    }

    private string[] Projects(string text, PersonalNote[] notes)
    {
        var explicitNames = ProjectNames().Matches(text).Select(m => m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value);
        return explicitNames.Concat(notes.Where(n => n.Kind == "项目" && n.Scope != "聊天").Select(n => n.Name))
            .Concat(Entries.SelectMany(e => e.Projects))
            .Where(p => p.Length is >= 2 and <= 24 && QwenRealtime.ValidName(p) && text.Contains(p, StringComparison.OrdinalIgnoreCase))
            .Distinct(Ignore).Take(3).ToArray();
    }

    private string[] RecentProjects(DateTimeOffset now) =>
        Entries.Where(e => e.Projects.Length > 0 && now >= e.Last && now - e.Last <= TimeSpan.FromMinutes(30))
            .OrderByDescending(e => e.Last).FirstOrDefault()?.Projects ?? [];

    public SharedVocabulary Observe(AppContextInfo context, string inserted, string final,
        DateTimeOffset now, PersonalNote[] notes)
    {
        if (!Enabled || !context.CanLearn || !DictationChange.Eligible(inserted) || !DictationChange.Eligible(final)) return this;
        var change = DictationChange.Extract(inserted, final);
        var reversal = DictationChange.Extract(final, inserted);
        var entries = Entries.ToList();
        // Undo a previously learned form even if the new spelling isn't eligible.
        if (inserted != final)
        {
            int conflict = entries.FindIndex(e => e.Corrections > 0 &&
                (reversal != null && e.Written == reversal.Written && Ignore.Equals(e.Heard, reversal.Heard) ||
                inserted.Contains(e.Written, StringComparison.Ordinal) &&
                inserted.Replace(e.Written, e.Heard, StringComparison.Ordinal) == final));
            if (conflict >= 0)
            {
                var old = entries[conflict];
                entries[conflict] = old with { Corrections = 0, Suppressed = true, Last = now };
                return this with { Entries = entries.ToArray() };
            }
            if (reversal != null && NameSounds.Similar(reversal.Heard, reversal.Written) &&
                !Ignore.Equals(reversal.Heard, reversal.Written) &&
                (NameCorrection.BuiltIn(reversal.Written) || entries.Any(e => e.Confirmed && e.Written == reversal.Written) ||
                 ConfirmedFamilies().Contains(reversal.Written)))
            {
                entries.RemoveAll(e => e.Written == reversal.Written && Ignore.Equals(e.Heard, reversal.Heard));
                entries.Insert(0, new(reversal.Heard, reversal.Written, 0, 0, context.Domains,
                    [context.App], [], now) { Suppressed = true });
                return this with { Entries = entries.Take(500).ToArray() };
            }
            if (change == null) return this;
        }
        var domains = context.Domains | Topics(final);
        var projects = Projects(final, notes);
        if (projects.Length == 0 && change != null) projects = RecentProjects(now);
        void Record(string source, string target, bool corrected)
        {
            var item = entries.Find(e => Ignore.Equals(e.Heard, source) && e.Written == target);
            if (item != null) entries.Remove(item);
            if (corrected)
            {
                entries.RemoveAll(e => e.Corrections == 0 && e.Heard == target && e.Written == target);
                for (int i = 0; i < entries.Count; i++)
                    if (Ignore.Equals(entries[i].Heard, source) && entries[i].Written != target)
                        entries[i] = entries[i] with { Corrections = Math.Clamp(entries[i].Corrections - 2, 0, 2) };
            }
            entries.Insert(0, new(source, target, Math.Min(100, (item?.Corrections ?? 0) + (corrected ? 1 : 0)),
                Math.Min(100000, (item?.Uses ?? 0) + 1), domains | (item?.Domains ?? Domain.None),
                new[] { context.App }.Concat(item?.Apps ?? []).Distinct().Take(8).ToArray(),
                projects.Concat(item?.Projects ?? []).Distinct(Ignore).Take(6).ToArray(), now)
                { Suppressed = item?.Suppressed == true && (item.Corrections + (corrected ? 1 : 0)) < 3 });
        }

        if (change != null) Record(change.Heard, change.Written, true);
        foreach (string word in ProperNames().Matches(final).Select(m => m.Value)
            .Where(w => w.Skip(1).Any(char.IsAsciiLetterUpper) || w.Length >= 5 && w.Any(char.IsLower))
            .Distinct(Ignore).Take(5))
        {
            if (word == change?.Written || word.Length > 16 || word.Length > 8 && word.All(char.IsUpper)) continue;
            var known = entries.Find(e => !e.Suppressed && e.Written == word);
            // Frequency from ASR/GPT alone must not extend the scope of a confirmed correction.
            if (known is { Corrections: > 0 })
            {
                entries[entries.IndexOf(known)] = known with { Uses = Math.Min(100000, known.Uses + 1), Last = now };
                continue;
            }
            Record(known?.Heard ?? word, word, false);
        }
        if (entries.SequenceEqual(Entries)) return this;
        return this with { Entries = entries.OrderByDescending(e => e.Corrections > 0).ThenByDescending(e => e.Last)
            .Take(500).ToArray() };
    }

    // Sum independent corrections for acoustically equivalent aliases only.
    // Never let an unrelated alias inherit confirmation from a popular target.
    private HashSet<string> ConfirmedFamilies() => Entries
        .Where(e => !e.Suppressed && e.Corrections > 0 && NameSounds.Similar(e.Heard, e.Written))
        .GroupBy(e => e.Written).Where(g => g.Sum(e => e.Corrections) >= 3)
        .Select(g => g.Key).ToHashSet();

    public IEnumerable<(string Label, string Title, string Detail, VocabularyEntry[] Items)> Groups()
    {
        var families = ConfirmedFamilies();
        foreach (var group in Entries.GroupBy(e => e.Written))
        {
            var items = group.ToArray();
            var first = items[0];
            string label = families.Contains(group.Key) || items.Any(e => e.Confirmed) ? "已学习" :
                items.All(e => e.Suppressed) ? "不替换" :
                items.Where(e => !e.Suppressed).OrderByDescending(e => e.Corrections).First().Label;
            string title = items.Length > 1 ? $"{group.Key} · {items.Length} 种写法" :
                first.Heard == first.Written ? first.Written : $"{first.Heard} → {first.Written}";
            string detail = string.Join(" · ", items.SelectMany(e => e.Apps).Distinct()) +
                $" · 使用 {items.Sum(e => e.Uses)} 次" + Environment.NewLine +
                string.Join(Environment.NewLine, items.Select(e =>
                    $"{e.Heard} · {(e.Suppressed ? "已停用" : $"纠正 {e.Corrections} 次")} · {e.Summary}"));
            yield return (label, title, detail, items);
        }
    }

    private IEnumerable<VocabularyEntry> Rank(AppContextInfo context, string text, DateTimeOffset now,
        PersonalNote[] notes, bool hotwords)
    {
        var topics = Topics(text);
        var projects = Projects(text, notes);
        var recent = projects.Length > 0 || !context.CanLearn ? [] : RecentProjects(now);
        var families = ConfirmedFamilies();
        int Score(VocabularyEntry e)
        {
            if (e.Suppressed || !e.Confirmed && !(e.Corrections > 0 && families.Contains(e.Written) &&
                NameSounds.Similar(e.Heard, e.Written))) return 0;
            bool hit = text.Contains(e.Heard, StringComparison.OrdinalIgnoreCase) ||
                text.Contains(e.Written, StringComparison.OrdinalIgnoreCase);
            bool project = projects.Intersect(e.Projects, Ignore).Any();
            bool topic = (topics & e.Domains) != 0;
            bool same = (context.Domains & e.Domains) != 0;
            bool session = recent.Intersect(e.Projects, Ignore).Any();
            bool spelling = Ignore.Equals(e.Heard.Replace(" ", ""), e.Written);
            bool global = spelling && (e.Written.Skip(1).Any(char.IsAsciiLetterUpper) ||
                    e.Written.Length >= 6 && char.IsAsciiLetterUpper(e.Written[0]) && e.Heard.Contains(' ')) ||
                e.Apps.Length >= 2 && e.Corrections >= 4 && e.Written.Length >= 5;
            // Ambiguous nouns and expansions need stronger evidence than merely opening an editor.
            bool ambiguous = e.Written.ToLowerInvariant() is "cursor" or "edge" or "apple" or "rust" or "python" or "agent" or "gemini" ||
                !spelling && e.Written.StartsWith(e.Heard, StringComparison.OrdinalIgnoreCase);
            if (ambiguous && !project && !topic && !(same && e.Heard.Length >= 3 && e.Heard.All(c => c >= '一'))) return 0;
            if (!global && !project && projects.Length > 0 && e.Projects.Length > 0) return 0;
            if (!global && !same && !topic && !project && !session) return 0;
            if (hotwords ? !context.CanLearn || !(global || project || same || session) : !hit) return 0;
            double days = (now - e.Last).TotalDays;
            return (hit ? 30 : 0) + (project ? 25 : session ? 14 : 0) + (topic ? 12 : 0) +
                (same ? 8 : 0) + (e.Apps.Contains(context.App) ? 3 : 0) + Math.Min(15, e.Corrections * 3) +
                (days <= 7 ? 6 : days <= 30 ? 3 : 0) + Math.Min(4, e.Uses / 3);
        }
        return Entries.Select(e => (Entry: e, Rank: Score(e))).Where(p => p.Rank > 0)
            .OrderByDescending(p => p.Rank).Select(p => p.Entry);
    }

    public string[] Hotwords(AppContextInfo context, DateTimeOffset now) =>
        !Enabled || !ShareHotwords || !context.CanLearn ? [] :
        Rank(context, "", now, [], true).Select(e => e.Written).Where(QwenRealtime.ValidName)
            .Distinct(Ignore).Take(12).ToArray();

    public WordRule[] Rules(AppContextInfo context, string text, DateTimeOffset now, WordRule[] manual, PersonalNote[] notes)
    {
        if (!Enabled || !DictationChange.Eligible(text)) return [];
        return Rank(context, text, now, notes, false)
            .Where(e => !NameCorrection.Contextual(e) && !NameSounds.ManualOverride(e.Heard, manual, notes))
            .DistinctBy(e => e.Heard, Ignore).Take(12).Select(e => new WordRule(e.Heard, e.Written)).ToArray();
    }
}
