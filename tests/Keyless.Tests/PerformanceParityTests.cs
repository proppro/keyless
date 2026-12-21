using Keyless.Core;

namespace Keyless.Tests;

public sealed class PerformanceParityTests
{
    [Fact]
    public void BoundedDistanceAgreesWithLegacyMatrixNearTheThreshold()
    {
        // Use only uncased letters outside the protected vocabulary.
        var rng = new Random(1514);
        const string alphabet = "请帮忙核对文件和消息内容发送给同事";
        char Pick() => alphabet[rng.Next(alphabet.Length)];
        for (int trial = 0; trial < 800; trial++)
        {
            int length = rng.Next(1, 90);
            var original = new string(Enumerable.Range(0, length).Select(_ => Pick()).ToArray());
            string next = original;
            int limit = (int)Math.Floor(length * .22);
            int edits = Math.Max(0, limit + rng.Next(-2, 6));
            for (int k = 0; k < edits && next.Length > 0; k++)
            {
                int p = rng.Next(next.Length);
                next = rng.Next(3) switch
                {
                    0 => next.Remove(p, 1),
                    1 => next.Insert(p, Pick().ToString()),
                    _ => next.Remove(p, 1).Insert(p, Pick().ToString())
                };
            }
            bool expected = next.Length > 0 && next.Length >= length * .62 && next.Length <= length * 1.35 + 3 &&
                Distance(original, next) <= limit;
            Assert.True(expected == PersonalAI.SafeToInsert(original, next), $"{trial} {original} => {next} ({Distance(original, next)} / {limit}, expected {expected})");
        }
    }

    private static int Distance(string a, string b)
    {
        var d = new int[a.Length + 1, b.Length + 1];
        for (int j = 0; j <= b.Length; j++) d[0, j] = j;
        for (int i = 1; i <= a.Length; i++)
        {
            d[i, 0] = i;
            for (int j = 1; j <= b.Length; j++)
                d[i, j] = a[i - 1] == b[j - 1] ? d[i - 1, j - 1]
                    : 1 + Math.Min(d[i - 1, j - 1], d[i - 1, j]);
        }
        return d[a.Length, b.Length];
    }

    [Fact]
    public void MidSentenceInsertionStillRequiresReview()
    {
        Assert.False(PersonalAI.SafeToInsert("请核对消息", "请核对新消息"));
        Assert.True(PersonalAI.SafeToInsert("请核对消息", "再请核对消息"));
    }

    [Fact]
    public void OriginalLengthGovernsTheLimitEvenWithLongCommonEnds()
    {
        string s = new('字', 2048);
        Assert.True(PersonalAI.SafeToInsert(s, s[..800] + new string('词', 450) + s[1250..]));
        Assert.False(PersonalAI.SafeToInsert(s, s[..800] + new string('词', 451) + s[1251..]));
        Assert.False(PersonalAI.SafeToInsert(s + "字", s));
        Assert.False(PersonalAI.SafeToInsert(s, s + "字"));
    }

    [Theory]
    [InlineData("不能", "能")]
    [InlineData("后天", "昨天")]
    [InlineData("三万", "两万")]
    [InlineData("-７.２%", "+７.２%")]
    [InlineData("Gemini", "Gemimi")]
    [InlineData("a@b.cn", "c@b.cn")]
    [InlineData("https://x.io/q", "https://x.io/r")]
    public void SmallChangesToProtectedTokensStillFail(string before, string after)
    {
        const string prefix = "请帮忙检查这份资料中的重要信息，确认之后再发给我。";
        Assert.False(PersonalAI.SafeToInsert(prefix + before, prefix + after));
        Assert.False(PersonalAI.SafeToInsert(prefix, prefix + before));
    }

    [Theory]
    [InlineData("请发邮件给张三@公司.中国", false)]
    [InlineData("联系 user.name+work@sub.example.com", false)]
    [InlineData("联系 @example.com", true)]
    [InlineData("请发给我验证码", false)]
    [InlineData("号码 123 4567 8901", false)]
    [InlineData("请把结果发给我", true)]
    public void SensitiveTextDetectionIsPreserved(string draft, bool allowed) =>
        Assert.Equal(allowed, PersonalAI.ShouldCorrect(draft));

    [Fact]
    public void RuleReuseRespectsScopeEditsUndoAndLocalOverrides()
    {
        var book = new MemoryBook([new("纠错", "测试词", "通用词"), new("纠错", "测试词", "开发词", "开发")], _ => { });
        var prefs = new Preferences();
        var baseline = new Writing([], true);
        string Apply(Scene scene) => book.Apply("测试词", scene, prefs, baseline);
        Assert.Equal("开发词", Apply(Scene.Editor));
        Assert.Equal("开发词", Apply(Scene.Editor));
        Assert.Equal("通用词", Apply(Scene.Chat));
        book.Remember([new("纠错", "测试词", "更新词")]);
        Assert.Equal("更新词", Apply(Scene.Chat));
        Assert.True(book.Undo());
        Assert.Equal("通用词", Apply(Scene.Chat));
        prefs = prefs with { Words = [new("测试词", "本地词")] };
        Assert.Equal("本地词", Apply(Scene.Editor));
        prefs.Words[0] = new("测试词", "手动词");
        Assert.Equal("手动词", Apply(Scene.Editor));
    }

    [Fact]
    public void ContextKeepsTheFirstTwelveWithStableTies()
    {
        var notes = Enumerable.Range(0, 500).Select(i => new PersonalNote("风格", $"风格{i}", $"偏好{i}")).ToArray();
        var book = new MemoryBook(notes, _ => { });
        var hits = book.Relevant("风格499", Scene.Editor);
        Assert.Equal(new[] { notes[4], notes[49], notes[499] }.Concat(notes.Where(n => n != notes[4]).Take(9)), hits);
    }
}
