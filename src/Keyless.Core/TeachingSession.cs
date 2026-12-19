using System.Text.RegularExpressions;

namespace Keyless.Core;

/// <summary>Local, turn-based vocabulary and style coaching. The transcript is not part of Preferences.</summary>
public sealed partial class TeachingSession(Preferences current, Func<Preferences, string?> save)
{
    private sealed record Proposal(string Summary, Preferences Settings, string[] Names, string? Referent = null);
    private Proposal? _proposal;
    private Preferences? _undo;
    private string? _heard, _lastName;
    public bool Pending => _proposal != null;
    public IReadOnlyList<string> OptionalNames => _proposal?.Names ?? [];
    public int Count => current.Words.Length;

    public const string Intro = "我可以学你的常用词和标点习惯。\n试试「我常用 Antigravity 和 Gemini」。";

    public string TeachEdit(string before, string after)
    {
        if (before.Length == 0 || after == before) return Intro;
        if ((Revision.Suggest(before, after) ??
            Revision.Suggest(before.Replace(" ", ""), after.Replace(" ", ""))) is { } pair)
            return ProposeWords([pair]);
        return "这次改动有好几种解释。请告诉我具体的词，比如「把吉米妮写成 Gemini」。";
    }

    public string Say(string message)
    {
        string text = message.Trim().TrimEnd('。', '！', '？', '?', '!');
        if (text.Length is 0 or > 256 || text.Any(char.IsControl))
        {
            _proposal = null;
            return "一次教我一件事，最多 256 个字。";
        }
        if (text is "取消" or "算了" or "不要" or "不对" or "不用了") return Cancel();
        if (text is "确认" or "好" or "好的" or "记住" or "对" or "保存" or "是的") return Confirm(false);
        if (text is "撤销" or "撤回" or "撤销上次") return Undo();
        // A new instruction retires the previous proposal. Never confirm a stale change.
        _proposal = null;
        if (text is "查看" or "记忆" or "你记住了什么" or "你记得什么" or "我的习惯" or "查看记忆")
            return Describe();
        if (text is "帮助" or "你好" or "怎么用") return Intro;
        if (text is "停止共享" or "关闭热词共享" or "不上传热词")
            return Propose(new("停止向千问发送所有个人热词，保留本地写法。", current with { SharedNames = [] }, []));
        if (text.StartsWith("试试") || text.StartsWith("测试"))
        {
            string sample = Strip(text[2..]);
            return sample.Length == 0 ? "在「试试」后面加一句想测试的话。" :
                "本机预览\n" + current.FinalizeDictation(new Writing(current.Words, true), sample, Scene.General);
        }
        if (text.StartsWith("忘记") || text.StartsWith("删除"))
        {
            string word = Strip(text[2..]);
            var removed = current.Words.Where(w => Same(w.Heard, word) || Same(w.Written, word)).ToArray();
            if (removed.Length == 0) return "没有找到这个个人词条。输入「查看」可以看最近教过我的写法。";
            var next = current.WithWords(current.Words.Except(removed).ToArray());
            return Propose(new($"删除与「{word}」有关的 {removed.Length} 个个人词条？", next, []));
        }
        if (text.Contains("空格") && ContainsAny(text, "英文", "英语", "中文", "中英", "单词", "混排"))
        {
            bool compact = ContainsAny(text, "不加", "不要", "别加", "不需要", "不用", "不留", "去掉", "去除", "省略");
            if (!compact && !ContainsAny(text, "留", "加", "恢复", "默认", "保留"))
                return "请告诉我「中英文之间不要空格」或「恢复默认中英文空格」。";
            return Propose(new(compact ? "中英文相邻时去掉空格，保留英文单词之间的空格。" :
                "恢复中英文混排的默认空格。", current with { CompactMixedText = compact }, []));
        }
        if (text.Contains("句号"))
        {
            bool omit = ContainsAny(text, "不要", "不加", "别加", "不带", "不需要", "不想", "不用", "省略", "去掉", "去除", "取消");
            if (!omit && !ContainsAny(text, "保留", "恢复", "正常", "默认")) return "想去掉末尾句号，还是恢复默认句号？";
            bool chat = ContainsAny(text, "聊天", "微信", "QQ", "qq", "消息");
            var next = chat ? current with { OmitChatPeriod = omit }
                : current with { OmitDictationPeriod = omit, OmitChatPeriod = false };
            if (chat && !omit && current.OmitDictationPeriod)
                return "目前所有听写都会去掉句号。请先告诉我「恢复默认句号」。";
            return Propose(new((chat ? "聊天软件（含微信和 QQ）" : "所有应用") +
                (omit ? "省略句末的中文句号。问号、感叹号保持原样。" : "保留千问返回的标点。"), next, []));
        }

        var alternative = Prefer().Match(text);
        if (alternative.Success)
            return ProposeWords([new(Strip(alternative.Groups[2].Value), Strip(alternative.Groups[1].Value))]);
        var pair = Mapping().Match(text);
        if (pair.Success)
        {
            string heard = Strip(pair.Groups[1].Value);
            string written = Strip(pair.Groups[2].Value);
            return ProposeWords([new(heard, written)]);
        }
        if (_lastName != null && FollowUp().Match(text) is { Success: true } follow)
            return ProposeWords([new(Strip(follow.Groups[1].Value), _lastName)]);
        if (_heard != null)
        {
            string written = Strip(text);
            if (written.StartsWith("写成") || written.StartsWith("改成")) written = Strip(written[2..]);
            return ProposeWords([new(_heard, written)]);
        }
        if (Misheard().Match(text) is { Success: true } misheard)
        {
            string heard = Strip(misheard.Groups[1].Value);
            if (!Term(heard)) return "请发一个短词，例如「听成了吉米妮」。";
            _proposal = null;
            _heard = heard;
            return $"「{heard}」应该写成什么？";
        }
        // Recognize names in ordinary typed sentences. Never infer replacements from full chat paragraphs.
        var names = EnglishNames().Matches(text).Select(m => m.Value).Where(QwenRealtime.ValidName)
            .Distinct(StringComparer.OrdinalIgnoreCase).Take(7).ToArray();
        if (names.Length > 6) return "这句话里的名字有点多。每次最多教我 6 个名字。";
        if (names.Length > 0)
        {
            // A casual lowercase mention should not override the product's official spelling.
            var normalized = names.Select(n => Same(n, "Antigravity") ? "Antigravity" :
                Same(n, "Gemini") ? "Gemini" : n);
            return ProposeWords(normalized.Select(n => new WordRule(n, n)).ToArray());
        }
        if (text.StartsWith("记住") || text.StartsWith("我常用"))
        {
            string name = Strip(text[(text.StartsWith("记住") ? 2 : 3)..]);
            if (Term(name)) return ProposeWords([new(name, name)]);
        }
        return "我可以学常用词、误听纠正和句号习惯。要纠正识别，先告诉我「听成了什么词」，我会追问正确写法。";
    }

    private string Describe()
    {
        var recent = current.Words.Reverse().Take(8).Select(w => w.Heard == w.Written ? w.Written : $"{w.Heard} → {w.Written}");
        string punctuation = current.OmitDictationPeriod ? "省略句号" : current.OmitChatPeriod ? "聊天时省略句号" : "保留原标点";
        string spacing = current.CompactMixedText ? "中英文间不留空格" : "默认间距";
        return $"个人词典共 {Count} 条，{punctuation}，{spacing}。" +
            (Count == 0 ? "" : "\n" + string.Join("、", recent)) +
            (current.SharedNames.Length == 0 ? "\n没有共享个人热词。" : $"\n千问热词：{string.Join("、", current.SharedNames)}。输入「停止共享」可关闭。");
    }

    private string ProposeWords(WordRule[] candidates)
    {
        var words = current.Words.ToList();
        var changes = new List<string>();
        foreach (var rule in candidates)
        {
            if (!Term(rule.Heard) || !Term(rule.Written))
                return "请用两个短词，避免单字、网址、长句和敏感信息。";
            var old = words.Find(w => Same(w.Heard, rule.Heard));
            // Casual mention of a word must not silently undo a prior replacement.
            if (rule.Heard == rule.Written && old != null && !Same(old.Heard, old.Written)) continue;
            if (old != null) words.Remove(old);
            words.Add(rule);
            string label = rule.Heard == rule.Written ? rule.Written : $"{rule.Heard} → {rule.Written}";
            if (old != null && old.Written != rule.Written) label += $"（原来是 {old.Written}）";
            changes.Add(label);
        }
        if (changes.Count == 0) return "这个词已经有专门的写法。可以输入「查看」，或明确告诉我怎么改。";
        if (words.Count > Writing.MaxRules) return $"个人词典最多 {Writing.MaxRules} 条。请先删除不用的词。";
        var next = current.WithWords([.. words]);
        var names = candidates.Select(c => c.Written).Where(QwenRealtime.ValidName)
            .Where(n => !next.SharedNames.Contains(n) && words.Any(w => w.Written == n))
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        return Propose(new("以后这样写可以吗？\n" + string.Join("\n", changes), next, names,
            candidates.Length == 1 ? candidates[0].Written : null));
    }

    private string Propose(Proposal next)
    {
        _heard = null;
        _proposal = next;
        return next.Summary;
    }

    public string Confirm(bool share)
    {
        if (_proposal is not { } proposal) return "还没有待确认的写法。";
        var next = proposal.Settings;
        if (share && proposal.Names.Length != 0)
            next = next with { SharedNames = [.. next.SharedNames, .. proposal.Names] };
        if (save(next) is { } problem) return problem;
        _undo = current;
        current = next;
        _proposal = null;
        _lastName = proposal.Referent;
        return _lastName == null ? "记住了。下次听写就会用上。" :
            $"记住了。还有别的误听，可以说「也听成…」，我会写成 {_lastName}。";
    }

    public string Cancel()
    {
        _proposal = null;
        _heard = null;
        return "已取消，没有保存。";
    }

    public string Undo()
    {
        if (_proposal != null || _heard != null) return Cancel();
        if (_undo == null) return "这次对话里没有可以撤销的修改。";
        if (save(_undo) is { } problem) return problem;
        current = _undo;
        _lastName = null;
        _undo = null;
        return "已撤销上次修改。";
    }

    private static bool ContainsAny(string text, params string[] values) => values.Any(text.Contains);
    private static bool Same(string x, string y) => x.Equals(y, StringComparison.OrdinalIgnoreCase);
    private static string Strip(string text) => text.Trim(' ', '：', ':', '「', '」', '“', '”', '"', '，', ',', '‘', '’', '。');
    private static bool Term(string s) => s.Length is >= 2 and <= 32 && s.Any(char.IsLetter)
        && s.All(c => char.IsLetterOrDigit(c) || c is '+' or '#' or ' ' or '.' or '-' or '_') &&
        !s.StartsWith("sk-", StringComparison.OrdinalIgnoreCase) && !s.Contains("..");

    [GeneratedRegex(@"^(?:请)?(?:以后|每次)?(?:请)?(?:当我说|我说|把|将|听成了?|识别成了?)?\s*(.+?)(?:的时候|时)?[，, ]*(?:都|就|请|帮我|统一|要)*(?:写成|改成|换成|改为|替换为|替换成|应该是|指的是|就是|→|=>|->|=)\s*(.+)$", RegexOptions.NonBacktracking)]
    private static partial Regex Mapping();

    [GeneratedRegex(@"^(?:我)?(?:喜欢|习惯|更喜欢|偏好)?用(.+?)(?:代替|替代)(.+)$")]
    private static partial Regex Prefer();

    [GeneratedRegex(@"^(?:也听成了?|也可能听成|还有|也被识别成)(.+)$")]
    private static partial Regex FollowUp();

    [GeneratedRegex(@"^(?:总是|老是|经常|刚才)?(?:被)?(?:听成了?|识别成了?|误听成了?)(.+)$")]
    private static partial Regex Misheard();

    [GeneratedRegex(@"(?<![a-zA-Z0-9_@./+:#-])[A-Za-z][A-Za-z0-9+#]{1,23}(?![a-zA-Z0-9_@./+:#-])")]
    private static partial Regex EnglishNames();
}
