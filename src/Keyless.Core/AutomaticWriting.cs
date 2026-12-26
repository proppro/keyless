using System.Buffers;
using System.Text;
using System.Text.RegularExpressions;

namespace Keyless.Core;

/// <summary>Local rules run after vocabulary matching, even without a ChatGPT account.</summary>
public static partial class AutomaticWriting
{
    [GeneratedRegex(@"(^|[，,。！？；]\s*)[嗯呃]+[，,、 ]+(?=\S)")]
    private static partial Regex Hesitation();

    [GeneratedRegex(@"(?:^|(?<=[，,；;。！？：:\s]))第([一二三四五六七八九十]|10|[1-9])(?:[点项条步个](?:是|为)?[，、：:, ]*|[，、：:, ]+|(?=修复|优化|添加|增加|检查|确认|修改|完成|整理|更新|准备|提交|联系|需要|要))")]
    private static partial Regex Ordinal();

    [GeneratedRegex(@"(?:^|(?<=[，,；;。！？：:\s]))(首先|其次|然后|再者|最后)[，、：:, ]*")]
    private static partial Regex Step();

    private const string Labels = "已完成|已解决|进行中|待处理|待办事项|待办|下一步|计划|风险|问题|原因|建议|解决方案|结论|背景|目标|需求|限制|前端|后端|测试|设计|今天|明天|本周|下周";
    private static readonly SearchValues<string> SectionLabels = SearchValues.Create(Labels.Split('|'), StringComparison.Ordinal);

    [GeneratedRegex(@"(?:^|(?<=[，,；;。！？\s]))(" + Labels + @")(?:方面|部分)?(?:是|为)?[：:，, ]+")]
    private static partial Regex Section();

    [GeneratedRegex(@"^(?:修复|优化|添加|增加|检查|确认|修改|完成|整理|更新|准备|提交|联系|安排|购买|发送|编写|实现|删除|测试|验证|支持|跟进|设计|发布|部署|开发|处理|调整|保留|取消|移除|重构|创建|补充|记录|通知|对接|导出|安装|下载|上传|同步|汇总|复核|买|写|查|做|改|发|开|关|看|清理|关闭|打开).+")]
    private static partial Regex ActionItem();

    [GeneratedRegex(@"(?:清单|待办(?:事项)?|要做的事|需要做的事|购物单|采购单|要买的东西|(?<![二两三四五六七八九十\d])[二两三四五六七八九十\d]+(?:件事|个任务|项任务|个要求|点要求|个问题|个改动|个目标))(?:有|是|包括)?[：:，,] *")]
    private static partial Regex ListIntro();

    [GeneratedRegex(@"[，,；;。！？、](?!\d)")]
    private static partial Regex Boundary();


    public static string Apply(string input, Preferences prefs)
    {
        if (prefs.Mode == DictationMode.Original || input.Length is 0 or > 16000) return input;
        string text = input.Trim();
        // Repair only the prose between protected literals. Keep the original line
        // endings of an existing list, quote or document.
        if (text.Contains("```")) return text;
        bool lines = text.AsSpan().ContainsAny('\r', '\n');
        if (lines || text.AsSpan().ContainsAny("`“”「」\"") || text.Contains("://"))
        {
            if (prefs.SimplifySpeech) text = RepairProse(text);
            return !lines && prefs.SplitParagraphs ? Paragraphs(text, prefs, protectLiterals: true) : text;
        }
        if (prefs.SimplifySpeech)
        {
            var clean = text.AsSpan().ContainsAny('嗯', '呃') ? Hesitation().Replace(text, "$1") : text;
            if (clean.Any(char.IsLetterOrDigit)) text = DictationPunctuation.Repair(SpokenText.Clean(clean));
        }
        if (prefs.GroupLists)
        {
            var sections = text.AsSpan().ContainsAny(SectionLabels) ? Section().Matches(text) : null;
            if (sections is { Count: >= 2 } && sections.Select(m => m.Groups[1].Value).Distinct().Skip(1).Any())
            {
                var parts = new List<string>();
                var intro = text[..sections[0].Index].Trim();
                if (intro.Length > 0) parts.Add(intro);
                for (int i = 0; i < sections.Count; i++)
                {
                    var body = Body(text, sections, i);
                    if (body.Length == 0) return text;
                    var list = Numbered(body) ?? OrderedSteps(body) ?? ParallelItems(body);
                    parts.Add(sections[i].Groups[1].Value + "：" + (list != null ? "\n" + list : body));
                }
                return string.Join("\n", parts);
            }
            var items = Numbered(text) ?? OrderedSteps(text) ?? ParallelItems(text);
            if (items != null) return items;
        }
        return prefs.SplitParagraphs ? Paragraphs(text, prefs) : text;
    }

    private static string RepairProse(string text)
    {
        var builder = new StringBuilder(text.Length);
        int offset = 0;
        foreach (Match match in Literal().Matches(text))
        {
            builder.Append(DictationPunctuation.Repair(text[offset..match.Index]));
            builder.Append(match.Value);
            offset = match.Index + match.Length;
        }
        return builder.Append(DictationPunctuation.Repair(text[offset..])).ToString();
    }

    [GeneratedRegex(@"https?://[^\s，。；！？]+|\x60[^\x60]*\x60|“[^”]*”|「[^」]*」|""[^""]*""")]
    private static partial Regex Literal();

    [GeneratedRegex(@"还有(?:一个|就是|一点|个问题)|另外(?:一个|就是|一点|我|请|需要)?|然后(?:就是|我们|请|你|我|再|可以|需要)|接下来|最后(?:我|请|再|是)|关于(?:这个|那个)|除此之外|第二(?:点|个问题)|第三(?:点|个问题)|再说(?:一下|说)|另一个问题|关于(?:语音|设置|模型)|我还(?:希望|发现|想)|图[一二三四五六七八九十1-9](?:呢|是|就是|要|里面|我|中)")]
    private static partial Regex Transition();

    [GeneratedRegex(@"(?:并且|但是|所以|如果|因为|虽然|或者|以及|而且|就是|为了|假如|还是|关于|是否|只要|即使|需要|希望|我觉得|我感觉|我想|想要|比如说|例如)[，,。\s]*$")]
    private static partial Regex Hanging();

    private static string Paragraphs(string text, Preferences prefs, bool protectLiterals = false)
    {
        bool structured = prefs.Mode == DictationMode.Structured;
        int target = structured ? 42 : 78;
        if (text.Length < target) return text;
        var masked = protectLiterals ? Literal().Replace(text, m => new string('·', m.Length)) : text;
        Span<bool> topics = text.Length <= 512 ? stackalloc bool[text.Length] : new bool[text.Length];
        topics.Clear();
        foreach (var topic in Transition().EnumerateMatches(masked)) topics[topic.Index] = true;
        StringBuilder? output = null;
        int start = 0;
        while (text.Length - start > target)
        {
            int cut = -1, best = int.MinValue;
            for (int i = start + (structured ? 12 : 23); i <= text.Length - 6; i++)
            {
                bool topic = topics[i];
                bool end = masked[i - 1] is '。' or '！' or '？' or '!' or '?' or '；' or ';';
                bool comma = masked[i - 1] is '，' or ',' && !char.IsDigit(masked[i]);
                if (!topic && !end) continue;
                if (topic && !end && Hanging().IsMatch(masked.AsSpan(Math.Max(start, i - 10), Math.Min(10, i - start)))) continue;
                if (topic && !end && !comma && masked[i - 1] is '的' or '和' or '在' or '是') continue;
                int score = (topic ? 38 : end ? 28 : 0) - Math.Abs(i - start - target);
                if (score > best) { best = score; cut = i; }
                if (i - start > target + 30) break;
            }
            if (cut < 0) break; // Never split a word or a protected literal just to fill a line.
            char last = text[cut - 1];
            bool replace = last is '，' or ',';
            output ??= new StringBuilder(text.Length + 32);
            output.Append(text, start, cut - start - (replace ? 1 : 0));
            if (replace || last is '”' or '」' || !char.IsPunctuation(last) && !char.IsWhiteSpace(last)) output.Append('。');
            output.Append("\n\n");
            start = cut;
        }
        if (output == null) return text;
        output.Append(text.AsSpan(start));
        if (!prefs.OmitDictationPeriod && !prefs.OmitChatPeriod && masked[^1] is >= '一' and <= '鿿')
            output.Append('。');
        return output.ToString();
    }

    private static string Body(string text, MatchCollection markers, int i)
    {
        int start = markers[i].Index + markers[i].Length;
        int end = i + 1 == markers.Count ? text.Length : markers[i + 1].Index;
        return text[start..end].Trim().TrimEnd('，', ',', '；', ';');
    }

    private static string? Numbered(string text)
    {
        if (!text.Contains('第')) return null;
        var markers = Ordinal().Matches(text);
        if (markers.Count < 2) return null;
        return RenderSteps(text, markers, false);
    }

    private static string? RenderSteps(string text, MatchCollection markers, bool transitions)
    {
        var lines = new List<string>();
        string heading = text[..markers[0].Index].Trim().TrimEnd('，', ',', '：', ':');
        if (heading.Length > 0) lines.Add(heading + (heading[^1] is '。' or '！' or '？' ? "" : "："));
        for (int i = 0; i < markers.Count; i++)
        {
            string label = markers[i].Groups[1].Value;
            if (transitions)
            {
                if (i > 0 && label == "首先" || i < markers.Count - 1 && label == "最后") return null;
            }
            else
            {
                int number = int.TryParse(label, out var value) ? value : "一二三四五六七八九十".IndexOf(label, StringComparison.Ordinal) + 1;
                if (number != i + 1) return null;
            }
            string body = Body(text, markers, i);
            if (body.Length == 0) return null;
            lines.Add($"{i + 1}. {body}");
        }
        return string.Join("\n", lines);
    }

    private static string? OrderedSteps(string text)
    {
        if (!text.Contains("首先") || !text.Contains("最后")) return null;
        var steps = Step().Matches(text);
        if (steps.Count < 2 || steps[0].Groups[1].Value != "首先" ||
            steps[^1].Groups[1].Value != "最后") return null;
        return RenderSteps(text, steps, true);
    }

    private static string? ParallelItems(string text)
    {
        var intro = ListIntro().Match(text);
        int offset = intro.Success ? intro.Index + intro.Length : 0;
        if (!intro.Success && !ActionItem().IsMatch(text)) return null;
        var parts = new List<string>();
        var boundaries = Boundary().EnumerateMatches(text, offset);
        while (offset < text.Length)
        {
            int end = boundaries.MoveNext() ? boundaries.Current.Index : text.Length;
            var body = text.AsSpan(offset, end - offset).Trim();
            if (body.Length is 0 or > 80) return null;
            string item = end < text.Length && text[end] is '。' or '！' or '？'
                ? string.Concat(body, text.AsSpan(end, 1)) : body.ToString();
            if (item.Length > 80 || !intro.Success && !ActionItem().IsMatch(item)) return null;
            parts.Add(item);
            offset = end + 1;
        }
        if (parts.Count < (intro.Success ? 2 : 3)) return null;
        string prefix = intro.Success ? text[..(intro.Index + intro.Length)].TrimEnd('，', ',', '：', ':', ' ') + "：\n" : "";
        return prefix + string.Join("\n", parts.Select(x => "• " + x));
    }
}
