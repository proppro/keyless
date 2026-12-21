using System.Text;
using System.Text.RegularExpressions;

namespace Keyless.Core;

// A deliberately small pronunciation key for short product names, never for prose.
// Collisions are candidates only. Context and user evidence are checked separately.
internal static partial class NameSounds
{
    [GeneratedRegex(@"(?<![A-Za-z0-9_./@\\#&=-])[A-Za-z]{5,24}(?![A-Za-z0-9_/@\\#&=-]|\.[A-Za-z0-9_])|[基鸡机吉奇琪杰洁捷凯柯科扣][利莉里勒乐丽力米咪得德迪][斯丝思士司尼妮奈克][斯丝思士司]?")]
    internal static partial Regex Tokens();

    // Only transliteration syllables that occur in supported names. Unknown Han
    // characters cannot form a fuzzy match. Explicit corrections can still be learned.
    private static string? Syllables(string s)
    {
        var key = new StringBuilder();
        foreach (char ch in s)
        {
            string part = ch switch
            {
                '基' or '鸡' or '机' or '吉' => "ji",
                '琪' or '奇' => "qi",
                '凯' => "kai",
                '利' or '莉' or '里' or '勒' or '乐' or '丽' or '力' => "li",
                '斯' or '丝' or '思' or '士' or '司' => "si",
                '杰' or '洁' or '捷' => "jie",
                '米' or '咪' => "mi",
                '妮' or '尼' or '奈' => "ni",
                '柯' or '科' or '扣' => "ko",
                '得' or '德' or '迪' => "de",
                '克' => "ke",
                _ => ""
            };
            if (part.Length == 0) return null;
            key.Append(part);
        }
        return key.ToString();
    }

    internal static string Key(string name)
    {
        if (name.Length is < 3 or > 24) return "";
        if (!char.IsAsciiLetter(name[0]))
            return Syllables(name) switch
            {
                "jilisi" or "qilisi" or "kailisi" => "kilis",
                "jimini" or "jiemini" => "jimini",
                "kodekesi" => "kodix",
                _ => ""
            };
        string letters = name.ToLowerInvariant().Replace(" ", "").Replace("ph", "f")
            .Replace("ght", "t").Replace("ck", "k").Replace("qu", "kw")
            .Replace("ey", "i").Replace("ee", "i").Replace("ie", "i")
            .Replace("er", "i").Replace("ks", "x");
        var key = new StringBuilder();
        for (int i = 0; i < letters.Length; i++)
        {
            char ch = letters[i] switch
            {
                'c' when i + 1 < letters.Length && "eiy".Contains(letters[i + 1]) => 's',
                'g' when i + 1 < letters.Length && "ei".Contains(letters[i + 1]) => 'j',
                'c' or 'q' => 'k',
                'y' or 'e' => 'i',
                'z' => 's',
                _ => letters[i]
            };
            if (!char.IsAsciiLetter(ch)) return "";
            if (key.Length == 0 || key[^1] != ch) key.Append(ch);
        }
        return key.ToString();
    }

    internal static bool Similar(string a, string b)
    {
        var key = Key(a);
        return key.Length >= 5 && key == Key(b);
    }

    internal static bool ManualOverride(string source, WordRule[] words, PersonalNote[] notes) =>
        words.Any(w => w.Heard.Equals(source, StringComparison.OrdinalIgnoreCase) ||
            w.Written.Equals(source, StringComparison.OrdinalIgnoreCase)) ||
        notes.Any(n => n.Kind is "专名" or "纠错" && n.Name.Equals(source, StringComparison.OrdinalIgnoreCase));
}
