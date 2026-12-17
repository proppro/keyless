using Keyless.Core;

namespace Keyless.Tests;

public sealed class EverydayTests
{
    private static readonly Writing Writer = new([], true);

    [Theory]
    [InlineData("用key less检查git hub上的README 点 md和positioning 点 md。", "用Keyless检查GitHub上的README.md和positioning.md。")]
    [InlineData("用deep seek、chat g p t 和 open a i 调 a p i。", "用DeepSeek、ChatGPT 和 OpenAI 调 API。")]
    [InlineData("在v s code用c plus plus和c sharp。", "在VS Code用C++和C#。")]
    [InlineData("把p d f转成ppt，导出json。", "把PDF转成PPT，导出JSON。")]
    [InlineData("https://github.com/api?name=codex api_key pro@openai.com v0.2.3 C# C++", "https://github.com/api?name=codex api_key pro@openai.com v0.2.3 C# C++")]
    [InlineData("微信发给我 i phone 和 mac os 版本", "微信发给我 iPhone 和 macOS 版本")]
    public void MixedTerms(string raw, string expected)
    {
        Assert.Equal(expected, Writer.Format(raw, WritingStyle.Natural));
        Assert.Equal(raw, Writer.Format(raw, WritingStyle.Verbatim));
        Assert.Equal(raw, new Writing([]).Format(raw, WritingStyle.Natural));
    }

    [Fact]
    public void LearnJoinedEnglishProductNames()
    {
        const string raw = "打开Cloud Nest应用。";
        var result = Learning.Propose(new(), raw, WritingStyle.Natural, Scene.General, raw, "打开CloudNest应用。");
        Assert.Equal(new WordRule("Cloud Nest", "CloudNest"), Assert.Single(result!.Next.Words));
        Assert.Null(Revision.Suggest("a small change", "asmall change"));
    }

    [Fact]
    public void NamesGenerateAliasesButExplicitSpellingsWin()
    {
        var writer = new Writing([new("飞云", "FlyCloud"), new("fly cloud", "飞云平台"), new("智研", "ZYA")], true);
        Assert.Equal("FlyCloud FlyCloud 飞云平台 ZYA ZYA", writer.Format("飞云 flycloud fly cloud z y a zya", WritingStyle.Natural));
    }

    [Theory]
    [InlineData("嗯嗯，我觉得那个这个方案可以。", "我觉得这个方案可以。")]
    [InlineData("你帮我帮我看一下", "你帮我看一下")]
    [InlineData("这个这个这个功能还需要优化", "这个功能还需要优化")]
    [InlineData("然后，然后我们开会。", "然后我们开会。")]
    [InlineData("不要，不要发布！", "不要，不要发布！")]
    [InlineData("不不不，不要发送。", "不不不，不要发送。")]
    [InlineData("这个，这个都要。", "这个，这个都要。")]
    [InlineData("一共 100，100 元。", "一共 100，100 元。")]
    [InlineData("我想，那个文件别删。", "我想，那个文件别删。")]
    [InlineData("真的真的很重要", "真的真的很重要")]
    public void SpeechKeepsMeaning(string raw, string expected)
    {
        Assert.Equal(expected, Writer.Format(raw, WritingStyle.Natural));
        Assert.Equal(raw, Writer.Format(raw, WritingStyle.Verbatim));
    }

    [Theory]
    [InlineData("我们周三开会，不对，周四开会。", "我们周四开会。")]
    [InlineData("明天，呃不，后天再去。", "后天再去。")]
    [InlineData("下周三，不对，是下周四。", "下周四。")]
    [InlineData("定在星期一，不对，改成星期二", "定在星期二")]
    public void DateCorrectionNeedsReview(string raw, string expected)
    {
        var plan = DictationPlan.Create(new(), Writer, raw, WritingStyle.Natural, Scene.General);
        Assert.Equal(ReviewReason.Correction, plan.Review);
        Assert.Equal(expected, plan.Text);
        Assert.Equal(new DictationPlan(raw, ReviewReason.None),
            DictationPlan.Create(new(), Writer, raw, WritingStyle.Verbatim, Scene.General));
    }

    [Theory]
    [InlineData("第一天出发，第二天回家。")]
    [InlineData("第一买牛奶，第三买面包")]
    [InlineData("先谈周四，再谈周五")]
    [InlineData("明天开会，不对，后天出发。")]
    [InlineData("明天不是后天")]
    [InlineData("20元，不对，30元")]
    public void DoNotGuess(string raw) =>
        Assert.Equal(new DictationPlan(raw, ReviewReason.None),
            DictationPlan.Create(new(), Writer, raw, WritingStyle.Natural, Scene.General));

    [Fact]
    public void NumberedListIsNeverSentAsKeystrokes()
    {
        const string raw = "第一买牛奶，第二买鸡蛋，第三买面包";
        var plan = DictationPlan.Create(new(), Writer, raw, WritingStyle.Natural, Scene.General);
        Assert.Equal("1. 买牛奶\n2. 买鸡蛋\n3. 买面包", plan.Text);
        Assert.Equal(ReviewReason.List, plan.Review);
        Assert.False(TextDelivery.CanType(plan.Text));
        Assert.Equal(raw, DictationPlan.Create(new() { CleanSpeech = false }, Writer, raw, WritingStyle.Natural, Scene.General).Text);
    }

    [Fact]
    public void RememberSpellingFromSelectionInLongSentence()
    {
        const string raw = "我在使用无件呢";
        var p = new Preferences();
        var proposal = Learning.Propose(p, raw, WritingStyle.Natural, Scene.General, raw, "我在使用无键呢", (4, 2));
        Assert.Empty(p.Words);
        Assert.Equal(new WordRule("无件", "无键"), Assert.Single(proposal!.Next.Words));
    }

    [Fact]
    public void FixAnExistingRuleWithoutChainingOrChangingOtherApps()
    {
        var p = new Preferences { Words = [new("飞云", "SkyBox")] };
        var proposal = Learning.Propose(p, "使用飞云", WritingStyle.Natural, Scene.General, "使用SkyBox", "使用FlyCloud");
        Assert.NotNull(proposal);
        Assert.Equal("SkyBox", Assert.Single(p.Words).Written);
        Assert.Equal(new WordRule("飞云", "FlyCloud"), Assert.Single(proposal.Next.Words));
        Assert.Equal("FlyCloud", new Writing(proposal.Next.Words, true).Format("fly cloud", WritingStyle.Natural));
    }

    [Theory]
    [InlineData("电话123456", "电话123457")]
    [InlineData("不要发送", "发送")]
    [InlineData("小红找小明", "小黄找小李")]
    [InlineData("甲和甲", "乙和甲")]
    public void IgnoreAmbiguousRevisions(string before, string after) =>
        Assert.Null(Learning.Propose(new(), before, WritingStyle.Natural, Scene.General, before, after));

    [Fact]
    public void RememberOnlyPunctuationAndOnlyForOneScene()
    {
        var p = new Preferences();
        var proposal = Learning.Propose(p, "知道了。", WritingStyle.Chat, Scene.Chat, "知道了", "知道了。");
        var next = proposal!.Next;
        Assert.Empty(next.Words);
        Assert.Equal("收到。", next.Compose(Writer, "收到", WritingStyle.Chat, Scene.Chat));
        Assert.Equal("收到", next.Compose(Writer, "收到", WritingStyle.Chat, Scene.Document));
        Assert.Equal("收到", next.Compose(Writer, "收到", WritingStyle.Verbatim, Scene.Chat));
        Assert.Equal("收到？", next.Compose(Writer, "收到？", WritingStyle.Chat, Scene.Chat));
        Assert.Null(Learning.Propose(next, "收到", WritingStyle.Verbatim, Scene.Chat, "收到", "收到。"));
    }
}
