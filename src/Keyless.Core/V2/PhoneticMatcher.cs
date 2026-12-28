using System.Text;
using System.Text.RegularExpressions;

namespace Keyless.Core.V2;

public enum EditClassification
{
    Rejected,
    HighConfidencePhoneticTech,
    ChineseHomophone,
    TechnicalSpellingVariant
}

/// <summary>
/// Offline cross-language phonetic similarity and anti-poisoning classifier.
/// Distinguishes genuine ASR phonetic mishearings (酷得克斯 -> Codex, 开雷斯 -> Keyless)
/// from product swaps (千问 -> DeepSeek), business changes (GET -> POST, 3点 -> 4点),
/// and mixed translations (赛神协调器 -> SessionCoordinator).
/// </summary>
public static partial class PhoneticMatcher
{
    [GeneratedRegex(@"^(?:[+-]?\d+(?:[.:/-]\d+)*%?|[\u4e00-\u9fff]*[零〇一二两三四五六七八九十百千万亿]+(?:点|元|块|万|亿|月|号|日|年|分|秒|天|次|个|周|条|项)?)$")]
    private static partial Regex NumberOrTime();

    [GeneratedRegex(@"\d|[点元块月号日年分秒天次个周条项]$|^[零〇一二两三四五六七八九十百]+[千万亿]")]
    private static partial Regex ExplicitQuantityOrTime();

    [GeneratedRegex(@"^[A-Za-z][A-Za-z0-9_.+#-]{1,47}$|^\.[A-Za-z][A-Za-z0-9_.+#-]{1,31}$")]
    private static partial Regex TechIdentifier();

    private static readonly HashSet<string> KnownProducts = new(StringComparer.OrdinalIgnoreCase)
    {
        "千问", "通义", "豆包", "文心", "元宝", "智谱", "讯飞", "微信", "飞书", "钉钉", "企微",
        "百度", "阿里", "腾讯", "字节", "华为", "苹果", "微软", "谷歌",
        "DeepSeek", "ChatGPT", "Codex", "Claude", "Gemini", "Cursor", "OpenAI", "Qwen", "Kimi",
        "Typeless", "Wispr", "GitHub", "GitLab"
    };

    private static readonly HashSet<string> StrictBusinessOrPolarityWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "GET", "POST", "PUT", "DELETE", "PATCH", "HEAD", "OPTIONS", "TRUE", "FALSE", "NULL", "AND", "OR", "NOT",
        "ON", "OFF", "YES", "NO", "ADD", "DEL", "MIN", "MAX", "ASC", "DESC", "DEV", "PROD", "TEST", "MAIN",
        "今天", "明天", "后天", "昨天", "上午", "下午", "晚上", "可以", "不行", "同意", "反对", "赞成", "开启", "关闭", "保留", "删除", "增加", "减少"
    };

    // High-frequency Chinese transliteration & homophone syllable table
    private static readonly Dictionary<char, string> Pinyin = new()
    {
        ['阿'] = "a", ['艾'] = "ai", ['爱'] = "ai", ['安'] = "an", ['奥'] = "ao",
        ['巴'] = "ba", ['白'] = "bai", ['班'] = "ban", ['包'] = "bao", ['贝'] = "bei", ['本'] = "ben", ['比'] = "bi", ['必'] = "bi", ['边'] = "bian", ['博'] = "bo", ['布'] = "bu",
        ['查'] = "cha", ['茶'] = "cha", ['陈'] = "chen", ['程'] = "cheng", ['池'] = "chi", ['初'] = "chu",
        ['达'] = "da", ['大'] = "da", ['代'] = "dai", ['丹'] = "dan", ['道'] = "dao", ['得'] = "de", ['德'] = "de", ['的'] = "de", ['迪'] = "di", ['地'] = "di", ['蒂'] = "di", ['点'] = "dian", ['丁'] = "ding", ['钉'] = "ding", ['顶'] = "ding", ['东'] = "dong", ['豆'] = "dou", ['斗'] = "dou", ['兜'] = "dou", ['杜'] = "du", ['度'] = "du", ['多'] = "duo",
        ['尔'] = "er", ['二'] = "er",
        ['发'] = "fa", ['法'] = "fa", ['凡'] = "fan", ['方'] = "fang", ['飞'] = "fei", ['菲'] = "fei", ['费'] = "fei", ['分'] = "fen", ['风'] = "feng", ['弗'] = "fu", ['福'] = "fu", ['付'] = "fu",
        ['盖'] = "gai", ['高'] = "gao", ['哥'] = "ge", ['格'] = "ge", ['歌'] = "ge", ['根'] = "gen", ['谷'] = "gu", ['古'] = "gu", ['顾'] = "gu", ['光'] = "guang", ['国'] = "guo",
        ['哈'] = "ha", ['海'] = "hai", ['汉'] = "han", ['杭'] = "hang", ['豪'] = "hao", ['赫'] = "he", ['黑'] = "hei", ['恒'] = "heng", ['鸿'] = "hong", ['胡'] = "hu", ['华'] = "hua", ['黄'] = "huang", ['慧'] = "hui",
        ['基'] = "ji", ['鸡'] = "ji", ['机'] = "ji", ['吉'] = "ji", ['极'] = "ji", ['集'] = "ji", ['加'] = "jia", ['佳'] = "jia", ['家'] = "jia", ['建'] = "jian", ['江'] = "jiang", ['杰'] = "jie", ['洁'] = "jie", ['捷'] = "jie", ['金'] = "jin", ['京'] = "jing", ['九'] = "jiu", ['聚'] = "ju", ['君'] = "jun",
        ['卡'] = "ka", ['开'] = "kai", ['凯'] = "kai", ['康'] = "kang", ['考'] = "kao", ['科'] = "ke", ['柯'] = "ke", ['克'] = "ke", ['可'] = "ke", ['客'] = "ke", ['肯'] = "ken", ['空'] = "kong", ['扣'] = "kou", ['酷'] = "ku", ['库'] = "ku", ['快'] = "kuai", ['昆'] = "kun",
        ['拉'] = "la", ['来'] = "lai", ['莱'] = "lai", ['兰'] = "lan", ['蓝'] = "lan", ['朗'] = "lang", ['劳'] = "lao", ['老'] = "lao", ['乐'] = "le", ['勒'] = "le", ['雷'] = "lei", ['类'] = "lei", ['黎'] = "li", ['李'] = "li", ['利'] = "li", ['莉'] = "li", ['里'] = "li", ['丽'] = "li", ['力'] = "li", ['理'] = "li", ['连'] = "lian", ['林'] = "lin", ['凌'] = "ling", ['灵'] = "ling", ['刘'] = "liu", ['龙'] = "long", ['鲁'] = "lu", ['路'] = "lu", ['陆'] = "lu", ['罗'] = "luo", ['洛'] = "luo",
        ['马'] = "ma", ['玛'] = "ma", ['迈'] = "mai", ['麦'] = "mai", ['曼'] = "man", ['猫'] = "mao", ['美'] = "mei", ['梅'] = "mei", ['门'] = "men", ['蒙'] = "meng", ['米'] = "mi", ['咪'] = "mi", ['密'] = "mi", ['明'] = "ming", ['摩'] = "mo", ['莫'] = "mo", ['墨'] = "mo", ['木'] = "mu",
        ['纳'] = "na", ['娜'] = "na", ['耐'] = "nai", ['奈'] = "nai", ['南'] = "nan", ['尼'] = "ni", ['妮'] = "ni", ['宁'] = "ning", ['牛'] = "niu", ['诺'] = "nuo",
        ['欧'] = "ou",
        ['帕'] = "pa", ['派'] = "pai", ['拍'] = "pai", ['潘'] = "pan", ['佩'] = "pei", ['彭'] = "peng", ['皮'] = "pi", ['平'] = "ping", ['普'] = "pu", ['浦'] = "pu",
        ['奇'] = "qi", ['琪'] = "qi", ['齐'] = "qi", ['启'] = "qi", ['千'] = "qian", ['钱'] = "qian", ['强'] = "qiang", ['乔'] = "qiao", ['青'] = "qing", ['清'] = "qing", ['庆'] = "qing", ['全'] = "quan", ['群'] = "qun",
        ['然'] = "ran", ['热'] = "re", ['人'] = "ren", ['日'] = "ri", ['荣'] = "rong", ['融'] = "rong", ['如'] = "ru", ['瑞'] = "rui", ['润'] = "run",
        ['萨'] = "sa", ['赛'] = "sai", ['塞'] = "sai", ['三'] = "san", ['森'] = "sen", ['沙'] = "sha", ['山'] = "shan", ['尚'] = "shang", ['神'] = "shen", ['深'] = "shen", ['沈'] = "shen", ['生'] = "sheng", ['圣'] = "sheng", ['盛'] = "sheng", ['师'] = "shi", ['石'] = "shi", ['时'] = "shi", ['实'] = "shi", ['史'] = "shi", ['世'] = "shi", ['士'] = "shi", ['事'] = "shi", ['书'] = "shu", ['鼠'] = "shu", ['舒'] = "shu", ['输'] = "shu", ['数'] = "shu", ['水'] = "shui", ['顺'] = "shun", ['思'] = "si", ['斯'] = "si", ['丝'] = "si", ['司'] = "si", ['四'] = "si", ['松'] = "song", ['宋'] = "song", ['苏'] = "su", ['速'] = "su", ['孙'] = "sun", ['索'] = "suo",
        ['塔'] = "ta", ['太'] = "tai", ['泰'] = "tai", ['坦'] = "tan", ['唐'] = "tang", ['陶'] = "tao", ['特'] = "te", ['腾'] = "teng", ['提'] = "ti", ['天'] = "tian", ['田'] = "tian", ['通'] = "tong", ['同'] = "tong", ['图'] = "tu", ['拓'] = "tuo",
        ['瓦'] = "wa", ['万'] = "wan", ['王'] = "wang", ['网'] = "wang", ['威'] = "wei", ['微'] = "wei", ['维'] = "wei", ['韦'] = "wei", ['伟'] = "wei", ['玮'] = "wei", ['卫'] = "wei", ['文'] = "wen", ['问'] = "wen", ['闻'] = "wen", ['沃'] = "wo", ['乌'] = "wu", ['无'] = "wu", ['吴'] = "wu", ['武'] = "wu", ['物'] = "wu",
        ['西'] = "xi", ['希'] = "xi", ['溪'] = "xi", ['夏'] = "xia", ['先'] = "xian", ['祥'] = "xiang", ['小'] = "xiao", ['晓'] = "xiao", ['协'] = "xie", ['谢'] = "xie", ['新'] = "xin", ['心'] = "xin", ['信'] = "xin", ['星'] = "xing", ['兴'] = "xing", ['修'] = "xiu", ['徐'] = "xu", ['许'] = "xu", ['轩'] = "xuan", ['雪'] = "xue", ['讯'] = "xun",
        ['亚'] = "ya", ['雅'] = "ya", ['严'] = "yan", ['言'] = "yan", ['颜'] = "yan", ['阳'] = "yang", ['杨'] = "yang", ['尧'] = "yao", ['耀'] = "yao", ['叶'] = "ye", ['一'] = "yi", ['伊'] = "yi", ['依'] = "yi", ['易'] = "yi", ['意'] = "yi", ['艺'] = "yi", ['亿'] = "yi", ['音'] = "yin", ['银'] = "yin", ['英'] = "ying", ['盈'] = "ying", ['永'] = "yong", ['优'] = "you", ['友'] = "you", ['于'] = "yu", ['余'] = "yu", ['宇'] = "yu", ['雨'] = "yu", ['语'] = "yu", ['玉'] = "yu", ['元'] = "yuan", ['源'] = "yuan", ['远'] = "yuan", ['月'] = "yue", ['越'] = "yue", ['云'] = "yun", ['运'] = "yun",
        ['泽'] = "ze", ['张'] = "zhang", ['章'] = "zhang", ['赵'] = "zhao", ['兆'] = "zhao", ['哲'] = "zhe", ['真'] = "zhen", ['震'] = "zhen", ['正'] = "zheng", ['政'] = "zheng", ['郑'] = "zheng", ['之'] = "zhi", ['知'] = "zhi", ['智'] = "zhi", ['中'] = "zhong", ['钟'] = "zhong", ['周'] = "zhou", ['舟'] = "zhou", ['洲'] = "zhou", ['朱'] = "zhu", ['竹'] = "zhu", ['卓'] = "zhuo", ['子'] = "zi", ['紫'] = "zi", ['自'] = "zi", ['宗'] = "zong", ['祖'] = "zu", ['左'] = "zuo"
    };

    public static bool IsBlockedBusinessSwap(string from, string to)
    {
        if (string.IsNullOrWhiteSpace(from) || string.IsNullOrWhiteSpace(to)) return true;

        // 1. Strict business / HTTP / polarity / relative-time tokens must NEVER be bound on either side (e.g. GET -> POST).
        if (StrictBusinessOrPolarityWords.Contains(from) || StrictBusinessOrPolarityWords.Contains(to))
            return true;

        // 2. Two-sided distinct known product swaps (e.g. 千问 -> DeepSeek, 豆包 -> 千问) must NEVER bind.
        //    One-sided phonetic mishearings INTO a known product (e.g. 千万 -> 千问, 斗包 -> 豆包, 酷得克斯 -> Codex) ARE allowed as context-sensitive soft hints!
        if (KnownProducts.Contains(from) && KnownProducts.Contains(to) && !from.Equals(to, StringComparison.OrdinalIgnoreCase))
            return true;

        // 3. Never bind an already-known product away to a different unrelated word.
        if (KnownProducts.Contains(from) && !from.Equals(to, StringComparison.OrdinalIgnoreCase))
            return true;

        // 4. Block two-sided numeric/time edits (3点 -> 4点, 五百 -> 五千) and explicit digit/unit edits (except tech identifiers like GPT-5).
        bool fromNum = NumberOrTime().IsMatch(from);
        bool toNum = NumberOrTime().IsMatch(to);
        if (fromNum && toNum) return true;
        if ((fromNum && ExplicitQuantityOrTime().IsMatch(from) && !TechIdentifier().IsMatch(to)) ||
            (toNum && ExplicitQuantityOrTime().IsMatch(to) && !TechIdentifier().IsMatch(to)))
            return true;

        return false;
    }

    public static EditClassification Classify(string from, string to)
    {
        from = from.Trim();
        to = to.Trim();
        if (from.Length < 2 || to.Length < 2 || from.Equals(to, StringComparison.Ordinal))
            return EditClassification.Rejected;
        if (IsBlockedBusinessSwap(from, to))
            return EditClassification.Rejected;
        if (PersonalAI.Sensitive(from) || PersonalAI.Sensitive(to))
            return EditClassification.Rejected;

        bool fromHasHan = from.Any(IsHan);
        bool toHasHan = to.Any(IsHan);

        // Case 1: Technical spelling variant (ASCII/tech -> ASCII/tech, e.g. Keyles -> Keyless, codex -> Codex, C++ / .NET)
        if (!fromHasHan && !toHasHan)
        {
            if (!TechIdentifier().IsMatch(to)) return EditClassification.Rejected;
            if (from.Equals(to, StringComparison.OrdinalIgnoreCase))
                return EditClassification.TechnicalSpellingVariant;

            string fa = EnglishPhoneticKey(from);
            string fb = EnglishPhoneticKey(to);
            if (fa.Length >= 3 && fb.Length >= 3 && (fa == fb || Levenshtein(fa, fb) <= 1))
                return EditClassification.TechnicalSpellingVariant;

            int dist = Levenshtein(from.ToLowerInvariant(), to.ToLowerInvariant());
            if (Math.Min(from.Length, to.Length) >= 4 && dist <= 2)
                return EditClassification.TechnicalSpellingVariant;

            return EditClassification.Rejected;
        }

        // Case 2: Chinese transliteration -> English/tech proper name (e.g. 酷得克斯 -> Codex, 开雷斯 -> Keyless)
        if (fromHasHan && !toHasHan && TechIdentifier().IsMatch(to))
        {
            // Must not be mixed semantic translation (e.g. "赛神协调器" -> "SessionCoordinator" has semantic Chinese words)
            if (from.Contains("协调") || from.Contains("服务") || from.Contains("引擎") || from.Contains("管理") || from.Contains("系统"))
                return EditClassification.Rejected;

            string? hanKey = ChinesePhoneticKey(from);
            string engKey = EnglishPhoneticKey(to);
            if (hanKey != null && engKey.Length >= 3)
            {
                double sim = PhoneticSimilarity(hanKey, engKey);
                if (sim >= 0.62)
                    return EditClassification.HighConfidencePhoneticTech;
            }
            return EditClassification.Rejected;
        }

        // Case 3: Chinese -> Chinese homophone/near-homophone (e.g. 云洲 -> 云舟)
        if (fromHasHan && toHasHan && from.Length == to.Length && from.Length is >= 2 and <= 6)
        {
            var pFrom = ChinesePinyinList(from);
            var pTo = ChinesePinyinList(to);
            if (pFrom != null && pTo != null && pFrom.Length == pTo.Length)
            {
                int diffChars = 0;
                bool allPhoneticClose = true;
                for (int i = 0; i < from.Length; i++)
                {
                    if (from[i] == to[i]) continue;
                    diffChars++;
                    if (pFrom[i] != pTo[i] && Levenshtein(pFrom[i], pTo[i]) > 1)
                        allPhoneticClose = false;
                }
                if (diffChars is >= 1 and <= 2 && allPhoneticClose)
                    return EditClassification.ChineseHomophone;
            }
        }

        return EditClassification.Rejected;
    }

    public static bool CanBindExplicitRelation(string oldWord, string newWord)
    {
        if (IsBlockedBusinessSwap(oldWord, newWord)) return false;
        // Even on explicit Remember, never bind two unrelated known product names (e.g. 千问 -> DeepSeek)
        var cls = Classify(oldWord, newWord);
        if (cls != EditClassification.Rejected) return true;

        // Allow explicit Remember for near-homophones or partial transliterations if not blocked business swap
        bool fromHasHan = oldWord.Any(IsHan);
        bool toHasHan = newWord.Any(IsHan);
        if (fromHasHan && !toHasHan && TechIdentifier().IsMatch(newWord))
        {
            string? hk = ChinesePhoneticKey(oldWord);
            string ek = EnglishPhoneticKey(newWord);
            return hk != null && ek.Length >= 3 && PhoneticSimilarity(hk, ek) >= 0.45;
        }
        return false;
    }

    private static bool IsHan(char c) => c is >= '\u4e00' and <= '\u9fff';

    internal static string[]? ChinesePinyinList(string s)
    {
        var arr = new string[s.Length];
        for (int i = 0; i < s.Length; i++)
        {
            if (!Pinyin.TryGetValue(s[i], out var py)) return null;
            arr[i] = py;
        }
        return arr;
    }

    internal static string? ChinesePhoneticKey(string s)
    {
        var sb = new StringBuilder();
        int unknown = 0;
        foreach (char c in s)
        {
            if (char.IsWhiteSpace(c)) continue;
            if (Pinyin.TryGetValue(c, out var py)) sb.Append(py);
            else if (char.IsAsciiLetter(c)) sb.Append(char.ToLowerInvariant(c));
            else unknown++;
        }
        if (unknown > 0 || sb.Length < 2) return null;
        return NormalizePhoneme(sb.ToString());
    }

    internal static string EnglishPhoneticKey(string s)
    {
        string lower = s.ToLowerInvariant()
            .Replace(" ", "").Replace("-", "").Replace("_", "")
            .Replace("ph", "f").Replace("ck", "k").Replace("qu", "kw")
            .Replace("x", "ks").Replace("au", "ao").Replace("ou", "ao")
            .Replace("ey", "i").Replace("ee", "i").Replace("ea", "i").Replace("ie", "i");
        return NormalizePhoneme(lower);
    }

    private static string NormalizePhoneme(string raw)
    {
        var sb = new StringBuilder(raw.Length);
        for (int i = 0; i < raw.Length; i++)
        {
            char c = raw[i];
            if (!char.IsAsciiLetter(c)) continue;
            char mapped = c switch
            {
                'c' when i + 1 < raw.Length && "eiy".Contains(raw[i + 1]) => 's',
                'c' or 'q' => 'k',
                'z' => 's',
                'y' => 'i',
                'e' => 'i',
                'o' => 'u',
                _ => c
            };
            if (sb.Length == 0 || sb[^1] != mapped) sb.Append(mapped);
        }
        return sb.ToString();
    }

    internal static double PhoneticSimilarity(string a, string b)
    {
        if (a.Length == 0 || b.Length == 0) return 0;
        int dist = Levenshtein(a, b);
        int maxLen = Math.Max(a.Length, b.Length);
        double baseSim = 1.0 - (double)dist / maxLen;
        // Also compare consonant skeletons so vowel shifts (ku-de-ke-si vs ko-de-ks) match strongly
        string ca = Consonants(a);
        string cb = Consonants(b);
        double consSim = ca.Length >= 2 && cb.Length >= 2
            ? 1.0 - (double)Levenshtein(ca, cb) / Math.Max(ca.Length, cb.Length)
            : baseSim;
        return Math.Max(baseSim, consSim * 0.95);
    }

    private static string Consonants(string s)
    {
        var sb = new StringBuilder(s.Length);
        foreach (char c in s)
            if (c is not ('a' or 'e' or 'i' or 'o' or 'u')) sb.Append(c);
        return sb.ToString();
    }

    internal static int Levenshtein(string a, string b)
    {
        if (a == b) return 0;
        if (a.Length == 0) return b.Length;
        if (b.Length == 0) return a.Length;
        Span<int> row = stackalloc int[b.Length + 1];
        for (int j = 0; j < row.Length; j++) row[j] = j;
        for (int i = 1; i <= a.Length; i++)
        {
            int diag = row[0]++;
            for (int j = 1; j <= b.Length; j++)
            {
                int above = row[j];
                row[j] = Math.Min(Math.Min(above, row[j - 1]) + 1, diag + (a[i - 1] == b[j - 1] ? 0 : 1));
                diag = above;
            }
        }
        return row[^1];
    }
}
