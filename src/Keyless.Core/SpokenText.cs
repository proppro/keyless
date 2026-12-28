using System.Text.RegularExpressions;

namespace Keyless.Core;

/// <summary>Conservative edits for dictation. Never compress arbitrary repeated words or numbers.</summary>
internal static partial class SpokenText
{
    [GeneratedRegex(@"\A(?:[嗯呃啊]+|就是说|然后呢|其实吧)[，,、]?\s*(?=(?:我觉得|我想|我们|我感觉|请帮我|这个|那个这个|现在|今天|明天|先|再|帮我))")]
    private static partial Regex LeadingHesitation();

    [GeneratedRegex(@"(^|[，,。！？；]\s*)(?:(?:嗯+|呃+|啊+|就是说|然后呢|其实吧|怎么说呢|那个啥)[，,、 ]+)+(?=\S)")]
    private static partial Regex PunctuatedFiller();

    [GeneratedRegex(@"(帮我|请问|我觉得|我想|我们|这个|那个|然后|就是)(?:[，, ]*\1)+")]
    private static partial Regex Restart();

    [GeneratedRegex(@"(^|我觉得|我想|[，,。！？!?]\s*)(?:(?:那个[，, ]*)+(?=这个(?:方案|项目|功能|问题|版本|文件))|(?:那个[，, ]+)+(?=(?:我觉得|我想|我们|就是|然后)))")]
    private static partial Regex FalseStart();

    public static string Clean(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return text;
        string cleaned = LeadingHesitation().Replace(text, "");
        if (cleaned.Any(char.IsLetterOrDigit)) text = cleaned;

        string mid = PunctuatedFiller().Replace(text, "$1");
        if (mid.Any(char.IsLetterOrDigit)) text = mid;

        if (text.Contains("那个")) text = FalseStart().Replace(text, "$1");
        return Restart().Replace(text, m =>
        {
            // Do not collapse a comparison or a two-item enumeration ("这个，这个都要").
            var word = m.Groups[1].Value;
            var rest = text.AsSpan(m.Index + m.Length);
            if (rest.IsEmpty || !char.IsLetter(rest[0])) return m.Value;
            if (word is "这个" or "那个" &&
                (m.Value.AsSpan().ContainsAny('，', ',') || rest.StartsWith("都") || rest.StartsWith("和"))) return m.Value;
            return word;
        });
    }
}
