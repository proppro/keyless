using System.Text.RegularExpressions;

namespace Keyless.Core.V2;

public sealed record FidelityVerdict(bool Accepted, string? ReasonCode, string? Detail = null)
{
    public static readonly FidelityVerdict Ok = new(true, null);
    public static FidelityVerdict Reject(string code, string detail) => new(false, code, detail);
}

/// <summary>
/// High-precision fidelity guard replacing the rigid 22% edit-distance rule.
/// Verifies: (1) non-empty/untruncated structure, (2) anti-preamble & anti-answering,
/// (3) hard fact & code/URL/number token conservation, (4) core negation & stance polarity conservation.
/// </summary>
public static partial class FidelityGuard
{
    [GeneratedRegex(@"^(?:好的[，,。！!]?|当然(?:可以)?[，,。！!]?|没问题[，,。！!]?|以下是|整理后(?:的内容|结果)?[：:]|这是为您整理的|我可以帮您|根据您的要求)")]
    private static partial Regex ChattyPreamble();

    // Numbers, amounts, versions, URLs, emails, paths, CLI flags, C++ / .NET / technical identifiers
    [GeneratedRegex(@"https?://\S+|[\w.+-]+@[\w.-]+\.\w+|--[A-Za-z0-9][A-Za-z0-9_-]*|(?:\.NET|C\+\+|C#)|[+-]?\d+(?:[.:/-]\d+)*%?")]
    private static partial Regex HardFactTokens();

    // Core Chinese negation tokens
    [GeneratedRegex(@"不|没|无|别|未|禁止|取消|拒绝")]
    private static partial Regex NegationTokens();

    // High-risk self-correction cue in source (where negation changes may be intentional)
    [GeneratedRegex(@"不对|不是|说错了|重说|改成")]
    private static partial Regex SourceSelfCorrection();

    // Known stance antonym pairs that must not be silently flipped
    private static readonly (string A, string B)[] StancePairs =
    [
        ("赞成", "反对"),
        ("同意", "反对"),
        ("支持", "反对"),
        ("允许", "禁止"),
        ("开启", "关闭"),
        ("保留", "删除"),
        ("可能", "一定"),
        ("大概", "肯定"),
        ("不超过", "约"),
        ("至少", "最多")
    ];

    public static FidelityVerdict Evaluate(
        string sourceText,
        string candidateText,
        string[]? allowedTargetTerms = null,
        string[]? recentContextSnippets = null)
    {
        if (string.IsNullOrWhiteSpace(candidateText))
            return FidelityVerdict.Reject("EMPTY_CANDIDATE", "润色返回空内容");

        string src = sourceText.Trim();
        string dst = candidateText.Trim();

        // 1. Structural completeness & anti-hallucination length bounds
        if (dst.StartsWith("```", StringComparison.Ordinal) || dst.EndsWith("```", StringComparison.Ordinal))
            return FidelityVerdict.Reject("FORMAT_WRAPPER", "包含代码围栏包装");

        if (dst.Length > src.Length * 1.85 + 24)
            return FidelityVerdict.Reject("CONTENT_EXPANDED", "输出异常扩写，疑似代答");

        if (src.Length >= 18 && dst.Length < Math.Max(4, src.Length * 0.28))
            return FidelityVerdict.Reject("CONTENT_TRUNCATED", "输出异常截断");

        foreach (char c in dst)
        {
            if (char.GetUnicodeCategory(c) == System.Globalization.UnicodeCategory.Format)
                return FidelityVerdict.Reject("CONTROL_CHAR", "包含不可见格式控制符");
        }

        // 2. Anti-preamble & anti-answering
        if (ChattyPreamble().IsMatch(dst) && !ChattyPreamble().IsMatch(src))
            return FidelityVerdict.Reject("CHATTY_PREAMBLE", "模型输出了对话引导语");

        // Guard against copying prior context verbatim into this utterance
        if (recentContextSnippets is { Length: > 0 })
        {
            foreach (var snippet in recentContextSnippets)
            {
                string trimmed = snippet.Trim();
                if (trimmed.Length >= 8 && dst.Contains(trimmed, StringComparison.Ordinal) &&
                    !src.Contains(trimmed, StringComparison.Ordinal))
                {
                    return FidelityVerdict.Reject("CONTEXT_ECHO", "输出复述了历史上下文内容");
                }
            }
        }

        // 3. Hard fact & technical token conservation (numbers, URLs, emails, CLI flags, C++, .NET)
        bool selfCorrected = SourceSelfCorrection().IsMatch(src);
        var allowed = allowedTargetTerms is { Length: > 0 }
            ? new HashSet<string>(allowedTargetTerms, StringComparer.OrdinalIgnoreCase)
            : null;

        var srcFacts = ExtractFactTokens(src);
        var dstFacts = ExtractFactTokens(dst);
        if (!FactsConserved(srcFacts, dstFacts, allowed, selfCorrected))
            return FidelityVerdict.Reject("FACT_CHANGED", "数字、链接或技术标识发生变化");

        // 4. Core negation & stance polarity conservation
        if (!selfCorrected)
        {
            int srcNeg = NegationTokens().Count(src);
            int dstNeg = NegationTokens().Count(dst);
            if ((srcNeg == 0 && dstNeg > 0) || (srcNeg > 0 && dstNeg == 0) || Math.Abs(srcNeg - dstNeg) >= 2)
                return FidelityVerdict.Reject("FACT_CHANGED", "核心否定词发生变化");

            foreach (var (a, b) in StancePairs)
            {
                bool srcA = src.Contains(a, StringComparison.Ordinal);
                bool srcB = src.Contains(b, StringComparison.Ordinal);
                bool dstA = dst.Contains(a, StringComparison.Ordinal);
                bool dstB = dst.Contains(b, StringComparison.Ordinal);
                if ((srcA && !srcB && !dstA && dstB) || (srcB && !srcA && !dstB && dstA))
                    return FidelityVerdict.Reject("FACT_CHANGED", $"立场或限定词发生反转（{a}/{b}）");
            }
        }

        return FidelityVerdict.Ok;
    }

    private static List<string> ExtractFactTokens(string text)
    {
        var list = new List<string>();
        foreach (Match m in HardFactTokens().Matches(text))
        {
            string val = m.Value.TrimEnd('.', ',', '。', '，');
            if (val.Length > 0) list.Add(val);
        }
        return list;
    }

    private static bool FactsConserved(List<string> src, List<string> dst, HashSet<string>? allowedTerms, bool selfCorrected)
    {
        if (src.Count == 0 && dst.Count == 0) return true;

        if (selfCorrected && src.Count >= 2)
        {
            // Self-correction ("3点，不对，改4点"): final corrected fact must survive, earlier superseded one may drop.
            if (dst.Count == 0) return false;
            string lastSrc = src[^1];
            if (!dst.Any(d => string.Equals(d, lastSrc, StringComparison.OrdinalIgnoreCase)))
                return false;
        }
        else
        {
            // Every source hard fact must still appear in destination (order-preserving subsequence)
            int j = 0;
            foreach (var token in src)
            {
                bool found = false;
                for (int k = j; k < dst.Count; k++)
                {
                    if (string.Equals(token, dst[k], StringComparison.OrdinalIgnoreCase))
                    {
                        j = k + 1;
                        found = true;
                        break;
                    }
                }
                if (!found) return false;
            }
        }

        // Prevent fabricated numbers/URLs/flags not in source (except numbering list indices "1.", "2." or explicitly allowed dictionary terms)
        foreach (var token in dst)
        {
            if (src.Any(s => string.Equals(s, token, StringComparison.OrdinalIgnoreCase))) continue;
            if (allowedTerms != null && allowedTerms.Contains(token)) continue;
            // Allow synthesized list index digits 1..20 when formatting a list
            if (int.TryParse(token, out int n) && n is >= 1 and <= 20) continue;
            return false;
        }

        return true;
    }
}
