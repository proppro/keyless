using System.Text.RegularExpressions;

namespace Keyless.Core.V2;

public enum SpokenAction
{
    Default,
    NumberList,
    BulletList,
    Paragraphs,
    NewlineSplit,
    KeepVerbatim,
    MildPoliteTone
}

public sealed record EditPlan(
    SpokenAction Action,
    string ContentText,
    string? DirectiveSpan,
    int? RequestedCount,
    int ActualCount,
    bool CountMismatch,
    bool AllowNaturalParagraphs,
    bool SkipLlmFastPath,
    string[] Reasons);

/// <summary>
/// Parses spoken formatting directives (D04, D25-D28, D32).
/// Core boundary: a directive is ONLY executed when paired with concrete content in the SAME utterance.
/// Empty commands ("帮我分点", "把上一条分成三段", "请帮我分析...") stay verbatim content and are NEVER executed.
/// </summary>
public static partial class SpokenDirectiveParser
{
    // Empty/meta requests referencing prior messages or asking the AI to answer/execute
    [GeneratedRegex(@"^(?:请|麻烦|帮我)?(?:把)?(?:上面|上一条|上一段|刚才那段|前面那段|这段|这个)(?:的)?(?:内容|文字|话)?.*(?:分成?[一二两三四五六七八九十\d]*[段条点项]|分点|分段|编号|换行|整理|改写|润色|总结|翻译).*$")]
    private static partial Regex ExternalReferenceCommand();

    // Postfix formatting directives: "...，刚才这两项编个号" / "...，帮我分点列一下" / "...，分两段"
    [GeneratedRegex(@"[，,。.\s]*(?:请|麻烦|帮我)?(?:把)?(?:刚才|上面|前面)?(?:这|这些|这两项|这三项|这几件事|这两件事|这些内容)?(?:给我)?(?:编个号|标个号|加上?编号|分点(?:列一下|列出)?|列成?清单|分成?(?<cnt>[一二两三四五六七八九十\d]+)[段条点项]|分段|换个?行)[。！!？?\s]*$")]
    private static partial Regex TrailingDirective();

    // Prefix formatting directives: "帮我分点列一下，先买牛奶再取快递" / "分三条，先备份，然后重启" / "下面这句保留原话。呃..."
    [GeneratedRegex(@"^(?:请|麻烦|帮我)?(?:下面这句|接下来这句|这段话?)?(?:(?<keep>保留原话|原样输出|不要润色|别润色)|(?<tone>说得客气一点|客气一点说|语气客气一点)|(?<num>编个号|标个号|分点(?:列一下|列出)?|列成?清单|分(?<cnt>[一二两三四五六七八九十\d]+)[条点项])|(?<para>分(?<pcnt>[一二两三四五六七八九十\d]+)?段))[，,：:。.\s]+(?<body>.+)$")]
    private static partial Regex LeadingDirective();

    // Direct no-punctuation keep-verbatim prefix: "保留原话嗯那个明天见。"
    [GeneratedRegex(@"^(?:请|麻烦|帮我)?(?:下面这句|接下来这句|这段话?)?(?:保留原话|原样输出|不要润色|别润色)(?<body>[^\s，,：:。.].+)$")]
    private static partial Regex LeadingKeepDirect();

    // Inline newline cue: "上午开会，另起一行，下午评审"
    [GeneratedRegex(@"(?<!文案是|写着|叫做|是[""“']?)[，,。.\s]*另起一行[，,。.\s]*")]
    private static partial Regex InlineNewlineCue();

    // Protected quotation / button label / third-party request patterns
    [GeneratedRegex(@"(?:文案是|按钮叫|标题是|写着)[""“' ]*(?:另起一行|分点|分段|编号)")]
    private static partial Regex LiteralLabelMention();

    [GeneratedRegex(@"^(?:小[一-龥]|[一-龥]{2,3}总|[一-龥]{2,3}老师|[A-Za-z]{2,16})[，,]\s*你(?:把|帮我|给)")]
    private static partial Regex ThirdPartyRequest();

    // Filler words / disfluencies that benefit from cloud LLM cleanup
    [GeneratedRegex(@"(?:^|[，,。\s])(?:嗯+|呃+|啊+|那个|就是说|然后呢|然后那个|其实吧|怎么说呢|那个啥|我我觉得|这这个|对对对)(?:[，,。\s]|$)|(?:就是说|然后呢|其实吧|怎么说呢|那个啥)")]
    private static partial Regex SpokenDisfluency();

    // High-risk self-correction signals ("三千，不对，三万")
    [GeneratedRegex(@"[，,\s](?:不对|不是|错了|改成|说错了|重说)[，,\s]")]
    private static partial Regex SelfCorrection();

    // Trailing mild tone cue: "...，说得客气点"
    [GeneratedRegex(@"[，,。.\s]*(?:帮我|请)?(?:说得|写得|改得)?(?:更)?(?:客气一点|客气点|委婉一点|正式一点)[。！!？?\s]*$")]
    private static partial Regex TrailingToneDirective();

    private static readonly HashSet<string> CleanShortReplies = new(StringComparer.Ordinal)
    {
        "好", "好的", "好呀", "好啊", "行", "行的", "可以", "收到", "知道了", "我知道了",
        "明白", "明白了", "好的明白", "没问题", "谢谢", "好的谢谢", "谢谢你", "辛苦了",
        "稍等", "马上", "马上到", "马上来", "我在", "在的", "我在家", "在路上", "我已经到了",
        "我到了", "先这样", "好的先这样", "不用了", "没事", "没关系", "不对", "是的", "对的",
        "不是", "不要", "不客气", "晚安", "早安", "再见", "拜拜"
    };

    public static EditPlan Parse(string raw, bool hasUnresolvedCandidateTerm = false)
    {
        var text = (raw ?? "").Trim();
        if (text.Length == 0)
            return new(SpokenAction.Default, "", null, null, 0, false, false, true, []);

        // 1. Protect literal mentions, third-party requests, and references to external/prior messages (D25, D32)
        if (LiteralLabelMention().IsMatch(text) || ThirdPartyRequest().IsMatch(text) || ExternalReferenceCommand().IsMatch(text))
        {
            return BuildDefaultPlan(text, hasUnresolvedCandidateTerm, ["SPOKEN_CONTENT"]);
        }

        // 2. Inline "另起一行" cue when bounded by concrete text on both sides
        if (InlineNewlineCue().IsMatch(text) && !text.StartsWith("另起一行", StringComparison.Ordinal) && !text.EndsWith("另起一行", StringComparison.Ordinal))
        {
            var parts = InlineNewlineCue().Split(text).Select(p => p.Trim()).Where(p => p.Length > 0).ToArray();
            if (parts.Length >= 2)
            {
                return new(
                    SpokenAction.NewlineSplit,
                    string.Join("\n", parts),
                    "另起一行",
                    null,
                    parts.Length,
                    false,
                    false,
                    SkipLlmFastPath: !SpokenDisfluency().IsMatch(text) && !hasUnresolvedCandidateTerm && VisibleUnits(text) <= 24,
                    ["VOICE_NEWLINE"]);
            }
        }

        // 3. Leading directive paired with concrete body
        var lead = LeadingDirective().Match(text);
        if (lead.Success)
        {
            string body = lead.Groups["body"].Value.Trim();
            if (VisibleUnits(body) >= 2)
            {
                string directive = text[..^body.Length].Trim();
                if (lead.Groups["keep"].Success)
                    return new(SpokenAction.KeepVerbatim, body, directive, null, 1, false, false, true, ["VOICE_KEEP"]);

                if (lead.Groups["tone"].Success)
                    return new(SpokenAction.MildPoliteTone, body, directive, null, 1, false, false, false, ["VOICE_TONE"]);

                if (lead.Groups["para"].Success)
                {
                    int? req = ParseChineseNumber(lead.Groups["pcnt"].Value);
                    return new(SpokenAction.Paragraphs, body, directive, req, 1, false, true, false, ["VOICE_PARAGRAPH"]);
                }

                if (lead.Groups["num"].Success)
                {
                    int? req = ParseChineseNumber(lead.Groups["cnt"].Value);
                    var items = SplitListItems(body);
                    bool mismatch = req.HasValue && items.Length > 0 && items.Length != req.Value;
                    var reasons = mismatch ? new[] { "VOICE_NUMBER", "COUNT_MISMATCH" } : new[] { "VOICE_NUMBER" };
                    // D27: format actual heard items cleanly without inventing missing items!
                    string formatted = items.Length >= 2 ? FormatNumbered(items) : body;
                    bool canSkip = items.Length >= 2 && !SpokenDisfluency().IsMatch(body) && !hasUnresolvedCandidateTerm;
                    return new(SpokenAction.NumberList, formatted, directive, req, items.Length, mismatch, false, canSkip, reasons);
                }
            }
        }

        var keepDirect = LeadingKeepDirect().Match(text);
        if (keepDirect.Success)
        {
            string body = keepDirect.Groups["body"].Value.Trim();
            if (VisibleUnits(body) >= 2)
                return new(SpokenAction.KeepVerbatim, body, text[..^body.Length].Trim(), null, 1, false, false, true, ["VOICE_KEEP"]);
        }

        // 4. Trailing mild tone directive
        var toneTail = TrailingToneDirective().Match(text);
        if (toneTail.Success)
        {
            string body = text[..toneTail.Index].Trim();
            if (VisibleUnits(body) >= 3)
                return new(SpokenAction.MildPoliteTone, body, toneTail.Value.Trim(), null, 1, false, false, false, ["VOICE_TONE"]);
        }

        // 5. Trailing formatting directive (numbering / bullets / paragraphs)
        var tail = TrailingDirective().Match(text);
        if (tail.Success)
        {
            string body = text[..tail.Index].Trim();
            if (VisibleUnits(body) >= 3)
            {
                string directive = tail.Value.Trim();
                int? req = ParseChineseNumber(tail.Groups["cnt"].Value);
                if (directive.Contains("段"))
                {
                    return new(SpokenAction.Paragraphs, body, directive, req, 1, false, true, false, ["VOICE_PARAGRAPH"]);
                }
                if (directive.Contains("行"))
                {
                    var parts = SplitListItems(body);
                    string formatted = parts.Length >= 2 ? string.Join("\n", parts) : body;
                    return new(SpokenAction.NewlineSplit, formatted, directive, null, parts.Length, false, false,
                        !SpokenDisfluency().IsMatch(body) && !hasUnresolvedCandidateTerm && parts.Length >= 2, ["VOICE_NEWLINE"]);
                }

                var items = SplitListItems(body);
                bool mismatch = req.HasValue && items.Length > 0 && items.Length != req.Value;
                var reasons = mismatch ? new[] { "VOICE_NUMBER", "COUNT_MISMATCH" } : new[] { "VOICE_NUMBER" };
                string numbered = items.Length >= 2 ? FormatNumbered(items) : body;
                bool canSkip = items.Length >= 2 && !SpokenDisfluency().IsMatch(body) && !hasUnresolvedCandidateTerm;
                return new(SpokenAction.NumberList, numbered, directive, req, items.Length, mismatch, false, canSkip, reasons);
            }
        }

        return BuildDefaultPlan(text, hasUnresolvedCandidateTerm, []);
    }

    private static EditPlan BuildDefaultPlan(string text, bool hasUnresolvedCandidateTerm, string[] reasons)
    {
        int units = VisibleUnits(text);
        bool hasDisfluency = SpokenDisfluency().IsMatch(text);
        bool hasSelfCorrection = SelfCorrection().IsMatch(text);
        string bare = text.TrimEnd('。', '！', '!', '？', '?', '，', ',', ' ');
        bool isCleanShortReply = CleanShortReplies.Contains(bare);
        // Only treat genuinely ambiguous short homophones as traps; don't block everyday "好的/我在家/我已经到了"
        bool hasHomophoneTrap = !isCleanShortReply && text.AsSpan().IndexOfAny("再地得做作哪像象") >= 0;
        // >=75 units allow natural paragraph breaks on topic shift (never auto-number without spoken cue)
        bool allowNaturalParagraphs = units >= 75;
        // D09: Fast-path skip for ultra-short clean utterances (<= 6 visible units, no disfluencies or homophone traps)
        bool skipFastPath = !hasDisfluency && !hasSelfCorrection && !hasUnresolvedCandidateTerm &&
            (isCleanShortReply || (units <= 6 && !hasHomophoneTrap));
        return new(SpokenAction.Default, text, null, null, 1, false, allowNaturalParagraphs, skipFastPath, reasons);
    }

    /// <summary>Counts visible semantic units: each CJK char = 1, each contiguous Latin/digit token = 1.</summary>
    public static int VisibleUnits(string text)
    {
        int count = 0;
        bool inAscii = false;
        foreach (char c in text)
        {
            if (char.IsWhiteSpace(c) || char.IsPunctuation(c))
            {
                inAscii = false;
                continue;
            }
            if (c is >= '\u4e00' and <= '\u9fff')
            {
                inAscii = false;
                count++;
            }
            else if (char.IsAsciiLetterOrDigit(c) || c is '+' or '#' or '_' or '-' or '.')
            {
                if (!inAscii)
                {
                    inAscii = true;
                    count++;
                }
            }
            else
            {
                inAscii = false;
                count++;
            }
        }
        return count;
    }

    internal static string[] SplitListItems(string body)
    {
        var raw = Regex.Split(body, @"(?:[，,；;。.\n]+|\s+)(?=(?:第一|第二|第三|第四|第五|首先|其次|再次|然后|最后|再|接着|还有|另外))|[，,；;。\n]+")
            .Select(s => s.Trim().TrimEnd('，', '。', '；', ',', ';'))
            .Where(s => s.Length > 0)
            .ToArray();
        return raw;
    }

    internal static string FormatNumbered(string[] items)
    {
        var lines = new string[items.Length];
        for (int i = 0; i < items.Length; i++)
        {
            string item = items[i].Trim();
            if (!item.EndsWith('。') && !item.EndsWith('！') && !item.EndsWith('？') && !item.EndsWith('.') && !item.EndsWith('!') && !item.EndsWith('?'))
                item += "。";
            lines[i] = $"{i + 1}. {item}";
        }
        return string.Join("\n", lines);
    }

    private static int? ParseChineseNumber(string s) => s switch
    {
        "一" or "1" => 1,
        "二" or "两" or "2" => 2,
        "三" or "3" => 3,
        "四" or "4" => 4,
        "五" or "5" => 5,
        "六" or "6" => 6,
        "七" or "7" => 7,
        "八" or "8" => 8,
        "九" or "9" => 9,
        "十" or "10" => 10,
        _ when int.TryParse(s, out int n) && n is >= 1 and <= 20 => n,
        _ => null
    };
}
