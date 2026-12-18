using System.Text.Json;
using System.Text.RegularExpressions;

namespace Keyless.Core;

/// <summary>Keep the evidence for each category intact. The optional, separately
/// labelled headline may compress selected sentences, never replace the source.</summary>
public sealed partial class VoiceNotes
{
    private static readonly string[] Labels = ["决定", "待办", "待确认", "注意", "背景"];
    private readonly string[] _sentences;
    private readonly string[] _labels;
    private readonly int[] _highlights;
    private string? Brief { get; init; }

    private VoiceNotes(string[] sentences, string[] labels, int[] highlights) =>
        (_sentences, _labels, _highlights) = (sentences, labels, highlights);

    // A decimal point, URL, version number or a pause before a negation is not a sentence break.
    [GeneratedRegex(@"(?<=[。！？；!?;])(?=[^。！？；!?;])|(?<=\.)\s+|[\r\n]+|(?<!问题[，,])(?<=[，,])\s*(?=另外[，,]?|下一步|(?:我们|最后|大家)决定|还有一个问题|待办事项|需要确认的是|风险是|预算(?:不能|不得|上限)|(?:由)?[一-鿿A-Za-z]{1,6}负责|请(?:大家|各位)|谁来|是否)")]
    private static partial Regex Breaks();

    [GeneratedRegex(@"[?？]|是否|能否|谁来|还没定|(?:未|没有|没|不|尚未)(?:决定|确定|确认)|待确认|要不要|什么时候|怎么办|吗[。！]?$|^(?:who|what|when|where|how|why)\b", RegexOptions.IgnoreCase)]
    private static partial Regex Question();

    [GeneratedRegex(@"不要|不能|禁止|切勿|不得|别忘|风险|注意|暂不|先别|不允许|不可以|严禁|上限|do not\b|must not\b|risk\b", RegexOptions.IgnoreCase)]
    private static partial Regex Caution();

    [GeneratedRegex(@"决定|结论|达成一致|确定采用|敲定|定在|确定为|同意采用|已确认|定下来|\b(?:decided|agreed|approved)\b", RegexOptions.IgnoreCase)]
    private static partial Regex Decision();

    [GeneratedRegex(@"负责|麻烦|请|需要|待办|记得|提醒|跟进|安排|下一步|务必|尽快|截止|必须|交给|帮我|计划|(?:今天|明天|后天|下周|周[一二三四五六日天]).{0,14}(?:提交|开会|联系|完成|发布|准备|交付|发给|发送|检查)|\b(?:please|must|todo|action item|need to|will)\b", RegexOptions.IgnoreCase)]
    private static partial Regex Action();

    private static string Classify(string line)
    {
        if (Question().IsMatch(line)) return "待确认";
        if (Caution().IsMatch(line)) return "注意";
        if (Decision().IsMatch(line)) return "决定";
        if (line.Contains("讨论了") || line.Contains("已经完成") || line.Contains("已提交")) return "背景";
        if (Action().IsMatch(line)) return "待办";
        return "背景";
    }

    public static VoiceNotes From(string draft)
    {
        string[] sentences = Breaks().Split(draft).Select(s => s.Trim()).Where(s => s.Length > 0).ToArray();
        var labels = sentences.Select(Classify).ToArray();
        var highlights = Enumerable.Range(0, sentences.Length)
            .OrderBy(i => Array.IndexOf(Labels, labels[i]))
            .ThenByDescending(i => Math.Min(sentences[i].Length, 36))
            .DistinctBy(i => sentences[i])
            .Take(sentences.Length >= 5 ? 2 : 1).Order().ToArray();
        return new(sentences, labels, highlights);
    }

    public bool CanRefine => _sentences.Length is >= 2 and <= 80 && _sentences.Sum(s => s.Length) <= 2800;
    public int Count => _sentences.Length;
    public string NumberedText => string.Join("\n", _sentences.Select((s, i) => $"{i + 1}. {s}"));

    // Require exactly one valid label per source sentence, in order, and 1–3 distinct source IDs.
    // Never accept rewritten text for the groups themselves.
    public VoiceNotes? Refine(string json)
    {
        if (!CanRefine) return null;
        try
        {
            using var result = JsonDocument.Parse(json);
            var root = result.RootElement;
            if (root.ValueKind != JsonValueKind.Object ||
                !root.TryGetProperty("labels", out var categories) || categories.ValueKind != JsonValueKind.Array ||
                categories.GetArrayLength() != _sentences.Length ||
                !root.TryGetProperty("summary", out var summary) || summary.ValueKind != JsonValueKind.Array ||
                summary.GetArrayLength() is < 1 or > 3) return null;
            var labels = new List<string>();
            foreach (var category in categories.EnumerateArray())
            {
                if (category.ValueKind != JsonValueKind.String || category.GetString() is not string label ||
                    !Labels.Contains(label)) return null;
                int index = labels.Count;
                string prior = _labels[index];
                // Preserve explicit evidence. A generic mention of a meeting
                // is not by itself evidence that anyone made a decision.
                labels.Add(prior != "背景" || label == "决定" || _sentences[index].Contains("讨论") ? prior : label);
            }
            var ids = new SortedSet<int>();
            foreach (var id in summary.EnumerateArray())
                if (id.ValueKind != JsonValueKind.Number || !id.TryGetInt32(out int n) ||
                    n < 1 || n > _sentences.Length || !ids.Add(n - 1)) return null;
            string evidence = string.Join(" ", ids.Select(i => _sentences[i]));
            string? brief = root.TryGetProperty("brief", out var value) && value.ValueKind == JsonValueKind.String
                ? value.GetString()?.Trim() : null;
            return new(_sentences, labels.ToArray(), ids.ToArray())
            {
                Brief = brief != null && CanCompress(evidence, brief) ? brief : null
            };
        }
        catch (JsonException) { return null; }
    }

    // A conservative extractive compression. Reject new names, rearranged clauses,
    // altered quantities and changed negations. Fall back to the selected sentences.
    private static bool CanCompress(string source, string brief)
    {
        if (brief.Length is 0 or > 90 || brief.Length >= source.Length ||
            brief.Any(char.IsControl) || !brief.Any(char.IsLetter) ||
            !Polish.PreservesDetails(source, brief)) return false;
        int pos = 0;
        foreach (var c in brief)
        {
            if (" ，。、；：！？,.?!".Contains(c)) continue;
            pos = source.IndexOf(c, pos);
            if (pos < 0) return false;
            ++pos;
        }
        return true;
    }

    public string Render()
    {
        if (_sentences.Length == 0) return "";
        var parts = new List<string>();
        if (_sentences.Length >= 3)
            parts.Add(Brief != null ? "AI 摘要　" + Brief :
                "摘要　" + string.Join(" ", _highlights.Select(i => _sentences[i])));
        foreach (string label in Labels)
        {
            var lines = _sentences.Where((_, i) => _labels[i] == label).ToArray();
            if (lines.Length == 0) continue;
            var title = label == "背景" && lines.Length == _sentences.Length ? "要点" : label;
            parts.Add(title + "　" + string.Join("\n　　　• ", lines));
        }
        return string.Join("\n", parts);
    }
}
