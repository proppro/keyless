using System.Text.Json;
using Keyless.Core;

namespace Keyless.Tests;

public sealed class ExperienceTests
{
    private static readonly Writing Technical = new([], true);

    [Theory]
    [InlineData("在吉特哈布用code x调a p i。", "在GitHub用Codex调API。")]
    [InlineData("git hub、codex 和 api", "GitHub、Codex 和 API")]
    [InlineData("C++ C# v0.2.1 12.50元 2026/5/7", "C++ C# v0.2.1 12.50元 2026/5/7")]
    [InlineData("rapid api_key apis API2 github.com /api/api.js", "rapid api_key apis API2 github.com /api/api.js")]
    public void TechnicalTermsAreBounded(string text, string expected)
    {
        Assert.Equal(expected, Technical.Format(text, WritingStyle.Natural));
        Assert.Equal(text, Technical.Format(text, WritingStyle.Verbatim));
    }

    [Fact]
    public void PersonalTermsTakePrecedenceWithoutRecursion()
    {
        var writer = new Writing([new("api", "接口"), new("应用", "api")], true);
        Assert.Equal("接口和api", writer.Format("API和应用", WritingStyle.Chat));
    }

    [Theory]
    [InlineData("打开吉特哈布。", "打开GitHub。", "吉特哈布", "GitHub")]
    [InlineData("这叫github", "这叫GitHub", "github", "GitHub")]
    [InlineData("无件", "无键", "无件", "无键")]
    public void IsolatesChange(string before, string after, string old, string next) =>
        Assert.Equal(new WordRule(old, next), Revision.Suggest(before, after));

    [Theory]
    [InlineData("王明，李明", "王红，李红")]
    [InlineData("小红去小明家", "小黄去小蓝家")]
    [InlineData("电话123456789", "电话123456788")]
    [InlineData("不要发送", "发送")]
    [InlineData("发送", "不要发送")]
    [InlineData("件", "键")]
    [InlineData("我在使用无件呢", "我在使用无键呢")]
    [InlineData("再见", "再见")]
    [InlineData("甲和甲", "乙和甲")]
    public void RejectsAmbiguousEdits(string before, string after) => Assert.Null(Revision.Suggest(before, after));

    [Fact]
    public void ImportValidatesBeforeMerging()
    {
        WordRule[] current = [new("甲", "A")];
        var bytes = JsonSerializer.SerializeToUtf8Bytes<WordRule[]>([.. current, new("乙", "B")]);
        Assert.Equal(2, Revision.Import(current, bytes).Length);
        Assert.Throws<ArgumentException>(() => Revision.Import([new("乙", "C")], bytes));
        Assert.Throws<JsonException>(() => Revision.Import([], "null"u8.ToArray()));
    }

    [Theory]
    [InlineData("Weixin", WritingStyle.Chat)]
    [InlineData("WeChat", WritingStyle.Chat)]
    [InlineData("WINWORD", WritingStyle.Natural)]
    [InlineData("Code", WritingStyle.Verbatim)]
    [InlineData("cursor", WritingStyle.Verbatim)]
    [InlineData("mycode", WritingStyle.Chat)]
    public void StyleIsOptInAndNeverOverridesVerbatim(string app, WritingStyle expected)
    {
        var p = new Preferences { Style = WritingStyle.Chat };
        Assert.Equal(p.Style, p.StyleFor(app));
        p = p with { WeChatStyle = true, WordStyle = true, EditorStyle = true };
        Assert.Equal(expected, p.StyleFor(app));
        Assert.Equal(WritingStyle.Verbatim, (p with { Style = WritingStyle.Verbatim }).StyleFor(app));
    }

    [Theory]
    [InlineData("明天，呃不，后天", "后天")]
    [InlineData("周四，不对，是周五。", "周五。")]
    [InlineData("不不不，不要发送", "不不不，不要发送")]
    [InlineData("先谈周四，再谈周五", "先谈周四，再谈周五")]
    [InlineData("20元，不对，30元", "20元，不对，30元")]
    public void CorrectionIsPreviewOnly(string input, string expected)
    {
        Assert.Equal(expected, Revision.Correct(input));
        Assert.Equal(input, Technical.Format(input, WritingStyle.Natural));
    }

    [Fact]
    public void LayoutOnlyChangesPreview()
    {
        Assert.Equal("1. 开会\n2. 写文档", Polish.Arrange("第一项、开会，第二项、写文档", Layout.List));
        Assert.Equal("甲。乙。丙。\n\n丁。", Polish.Arrange("甲。乙。丙。丁。", Layout.Paragraphs));
        Assert.False(TextDelivery.CanType(Polish.Arrange("请核对。", Layout.Email)));
    }

    [Theory]
    [InlineData("明天上午9点开会。下午3点提交报告。", false)]
    [InlineData("1. 10:00\n2. 13:00", false)]
    [InlineData("明天上午9点开会。上午3点提交报告。不要提前发布。", false)]
    [InlineData("1. 明天上午9点开会。\n2. 下午3点提交报告。\n3. 不要提前发布。", true)]
    public void RejectsRiskyProposals(string proposal, bool allowed) =>
        Assert.Equal(allowed, Polish.PreservesDetails("明天上午9点开会。下午3点提交报告。不要提前发布。", proposal));

    [Fact]
    public void SubmissionCannotPromiseReceipt()
    {
        Assert.Equal(DeliveryResult.Blocked, TextDelivery.Submission(0, 4));
        Assert.Equal(DeliveryResult.Incomplete, TextDelivery.Submission(3, 4));
        Assert.Equal(DeliveryResult.Inserted, TextDelivery.Submission(4, 4));
        Assert.False(TextDelivery.CanType("甲\uD800"));
    }
}
