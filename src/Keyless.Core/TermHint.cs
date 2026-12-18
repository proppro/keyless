using System.Text.RegularExpressions;

namespace Keyless.Core;

/// <summary>A single ambiguous spelling for the preview. Never part of automatic delivery.</summary>
public sealed partial record TermHint(string Heard, string Written, string Preview)
{
    [GeneratedRegex(@"(?:提交到|推送到|上传到|检查|查看|打开|搜索|查找一下) *(?<term>data(?: +hub)?) *(?=(?:上的? *(?:API|代码|项目|仓库)|仓库))", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Repository();

    [GeneratedRegex(@"(?:写|编写|执行|运行|生成)(?:了)?(?:一个|一段)? *Python *(?<term>搅拌)(?=[，。！？,!? ]|$)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Script();

    public static TermHint? Suggest(string text, Preferences prefs, WritingStyle style)
    {
        if (style == WritingStyle.Verbatim || !prefs.TechnicalTerms || text.Length > 2048 ||
            text.AsSpan().ContainsAny("/@\\`")) return null;
        var repo = Repository().Match(text);
        var script = Script().Match(text);
        if (repo.Success == script.Success) return null;
        var match = repo.Success ? repo : script;
        if (match.NextMatch().Success) return null;
        var term = match.Groups["term"];
        if (prefs.Words.Any(w => w.Written.Trim().Equals(term.Value, StringComparison.OrdinalIgnoreCase)))
            return null;
        string target = repo.Success ? "GitHub" : "脚本";
        string prefix = text[..term.Index].TrimEnd(' ');
        string suffix = text[(term.Index + term.Length)..];
        return new(term.Value, target, prefix + " " + target + (repo.Success ? " " + suffix.TrimStart(' ') : suffix));
    }
}
