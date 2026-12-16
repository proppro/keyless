using Keyless.Core;

namespace Keyless.Tests;

public sealed class WritingTests
{
    private static readonly Writing Writer = new([
        new("吉特", "JIT"), new("吉特哈布", "GitHub"),
        new("git hub", "GitHub"), new("api", "API"),
        new("代号甲", "代号乙"), new("代号乙", "终稿")
    ]);

    [Theory]
    [InlineData("嗯，呃，我到了。", "我到了。")]
    [InlineData("我想，嗯，下午再去。", "我想，下午再去。")]
    [InlineData("呃, 你好。", "你好。")]
    [InlineData("嗯。", "嗯。")]
    [InlineData("嗯？", "嗯？")]
    [InlineData("嗯，", "嗯，")]
    [InlineData("我想，那个文件别删。", "我想，那个文件别删。")]
    [InlineData("不不不，不要发送。", "不不不，不要发送。")]
    [InlineData("下周三，不对，是周四。", "下周三，不对，是周四。")]
    [InlineData("  收到  ", "收到")]
    [InlineData("用吉特哈布管理吉特。", "用GitHub管理JIT。")]
    [InlineData("我在Git Hub查api接口。", "我在GitHub查API接口。")]
    [InlineData("rapid api_key apis git hub2", "rapid api_key apis git hub2")]
    [InlineData("代号甲，代号乙。", "代号乙，终稿。")]
    [InlineData("你好🙂，会在 10:30 开始。", "你好🙂，会在 10:30 开始。")]
    [InlineData("", "")]
    public void NaturalPreservesIntent(string source, string expected) =>
        Assert.Equal(expected, Writer.Format(source, WritingStyle.Natural));

    [Theory]
    [InlineData("嗯，收到。", "收到")]
    [InlineData("你来吗？", "你来吗？")]
    [InlineData("好！", "好！")]
    [InlineData("第一句。第二句。", "第一句。第二句")]
    [InlineData("v1.2.3", "v1.2.3")]
    public void ChatOnlyDropsClosingFullStop(string source, string expected) =>
        Assert.Equal(expected, Writer.Format(source, WritingStyle.Chat));

    [Fact]
    public void RawNeverAppliesDictionaryOrCleanups()
    {
        const string phrase = "嗯，吉特哈布。";
        Assert.Equal(phrase, Writer.Format(phrase, WritingStyle.Verbatim));
    }

    [Fact]
    public void LiteralReplacementEvenWithRegexSymbols()
    {
        var writing = new Writing([new("C++", "$1.NET")]);
        Assert.Equal("用$1.NET", writing.Format("用C++", WritingStyle.Natural));
    }

    [Fact]
    public void FallsBackToShorterTermAfterBoundaryRejection()
    {
        var writer = new Writing([new("工具A", "长"), new("工具", "短"), new("A", "甲")]);
        Assert.Equal("短ABC，长，甲，a_1", writer.Format("工具ABC，工具a，a，a_1", WritingStyle.Natural));
    }

    [Fact]
    public void NoChangeReturnsOriginalStringEvenForRejectedMatches()
    {
        const string input = "rapid api_key apis git hub2";
        Assert.Same(input, Writer.Format(input, WritingStyle.Natural));
    }

    [Fact]
    public void IndexedSearchAgreesWithLiteralMatchingAcrossLanguages()
    {
        WordRule[] rules = [
            new("甲", "A"), new("甲乙", "B"), new("乙", "甲"), new("API", "接口"),
            new("🙂", "笑"), new("AB", "短"), new("AB.C", "长"), new("É", "法"),
            new("Ω", "希"), new("𐐀", "辅"), new("用A", "用甲"), new("用", "使"),
            .. Enumerable.Range(0, 188).Select(i => new WordRule($"词{i}", $"写法{i}"))
        ];
        var writer = new Writing(rules);
        var ordered = rules.OrderByDescending(x => x.Heard.Length).ToArray();
        string[] atoms = ["甲", "乙", "a", "ab", ".c", "API", "用", "é", "ω", "𐐨",
            "🙂", "_", "词18", "词181", "词0", "3", "，", " ", "S", "api", "中文"];
        var random = new Random(42);
        for (int sample = 0; sample < 250; sample++)
        {
            var text = string.Concat(Enumerable.Range(0, 24).Select(_ => atoms[random.Next(atoms.Length)])).Trim();
            var expected = new System.Text.StringBuilder();
            for (int pos = 0; pos < text.Length;)
            {
                var match = ordered.FirstOrDefault(rule =>
                    text.AsSpan(pos).StartsWith(rule.Heard, StringComparison.OrdinalIgnoreCase) &&
                    !(pos > 0 && Word(text[pos - 1]) && Word(rule.Heard[0])) &&
                    !(pos + rule.Heard.Length < text.Length && Word(rule.Heard[^1]) && Word(text[pos + rule.Heard.Length])));
                if (match is null) expected.Append(text[pos++]);
                else { expected.Append(match.Written); pos += match.Heard.Length; }
            }
            Assert.Equal(expected.ToString(), writer.Format(text, WritingStyle.Natural));
        }
        static bool Word(char c) => char.IsAsciiLetterOrDigit(c) || c == '_';
    }

    [Fact]
    public void InvalidEntriesCannotSilentlyShadowOtherRules()
    {
        Assert.Throws<ArgumentException>(() => new Writing([new(" Git ", "甲"), new("git", "乙")]));
        Assert.Throws<ArgumentException>(() => new Writing([new("", "甲")]));
        Assert.Throws<ArgumentException>(() => new Writing([new("甲", "按\n回车")]));
        Assert.Throws<ArgumentException>(() => new Writing([new("a", new string('b', 129))]));
        Assert.Throws<ArgumentException>(() => new Writing(Enumerable.Range(0, 201).Select(i => new WordRule($"词{i}", "甲"))));
    }
}
