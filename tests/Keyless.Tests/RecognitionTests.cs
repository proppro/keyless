using Keyless.Core;

namespace Keyless.Tests;

public class RecognitionTests
{
    private static string Draft(string raw, Preferences? preferences = null, WritingStyle style = WritingStyle.Natural)
    {
        var p = preferences ?? new Preferences();
        return DictationPlan.Create(p, new Writing(p.Words, p.TechnicalTerms), raw, style, Scene.General).Text;
    }

    [Theory]
    [InlineData("我现在在用扣袋来写文件，然后。你帮我查找一下git hub上的仓库。", "我现在在用 Codex 来写文件，然后你帮我查找一下 GitHub 上的仓库。")]
    [InlineData("你帮我查找一下嗯ge上。我的仓库。", "你帮我查找一下 GitHub 上我的仓库。")]
    [InlineData("用code。x检查git。hub上的代码。", "用 Codex 检查 GitHub 上的代码。")]
    [InlineData("我用koex写代码。", "我用 Codex 写代码。")]
    [InlineData("使用codeex检查github上的a p i文档。", "使用 Codex 检查 GitHub 上的 API 文档。")]
    [InlineData("把代码提交到给他仓库。", "把代码提交到 GitHub 仓库。")]
    [InlineData("检查ge up上的项目。", "检查 GitHub 上的项目。")]
    [InlineData("你知道。这个项目吗。", "你知道这个项目吗？")]
    [InlineData("我想说的是。这个软件很好用。", "我想说的是，这个软件很好用。")]
    [InlineData("你好, 今天好吗?", "你好，今天好吗？")]
    [InlineData("请看README.md和Node.js。", "请看 README.md 和 Node.js。")]
    public void EverydayOutput(string input, string expected)
    {
        Assert.Equal(expected, Draft(input));
        Assert.Equal(expected, Draft(expected));
        Assert.Equal(input, Draft(input, style: WritingStyle.Verbatim));
    }

    [Theory]
    [InlineData("把文件放到扣袋里，明天给他。")]
    [InlineData("把资料交给他仓库的管理员。")]
    [InlineData("我用口袋来装东西。")]
    [InlineData("你给他哈。G他。ge up。ge号。")]
    [InlineData("打开地图看一下这个项目。")]
    [InlineData("你知道吗？然后呢？")]
    [InlineData("C++ C# api_key /codex.exe https://github.com/api?q=codex me@github.com v0.2.5 10.25")]
    [InlineData("别把钱发给他！不要上传到他的仓库。")]
    [InlineData("我用code写代码。")]
    public void NoGuessing(string text) => Assert.Equal(text, Draft(text));

    [Fact]
    public void PreferencesWin()
    {
        var custom = new Preferences { Words = [new("扣袋", "本地助手")] };
        Assert.Equal("我在用本地助手写文件", Draft("我在用扣袋写文件", custom));
        Assert.Equal("使用扣袋写文件", Draft("使用扣袋写文件", new() {TechnicalTerms = false}));
        Assert.Equal("然后。你帮我", Draft("然后。你帮我", new() {CleanSpeech = false}));
        Assert.Equal("我在用 Codex 写文件", Draft("我在用扣袋写文件。", style: WritingStyle.Chat));
    }

    [Fact]
    public void PunctuationCanOnlyChangeMarks()
    {
        const string text = "请用 Codex 检查 GitHub 上的 API 文档";
        Assert.Equal(text + "。", DictationPunctuation.Restore(text, _ => "请用Codex检查GitHub上的API文档。"));
        foreach (var invalid in new [] { "", "请用Codex检查文档。", "请用Code，x检查GitHub上的API文档。", "请用Codex检查GitHub上的API文档。再见！" })
            Assert.Equal(text, DictationPunctuation.Restore(text, _ => invalid));
        Assert.Equal("我觉得这个功能还可以。", DictationPunctuation.Restore("我觉得。这个功能。还可以。", s => s + "。"));
    }

    [Theory]
    [InlineData("我们周四开会，不对，周五开会。")]
    [InlineData("价格是12.50元。")]
    [InlineData("查看https://github.com。")]
    [InlineData("版本号v0.2.5")]
    [InlineData("请不要发送！")]
    [InlineData("第一买茶，第二买水。")]
    public void LeaveSensitiveFormattingAlone(string text) =>
        Assert.Equal(text, DictationPunctuation.Restore(text, _ => throw new Exception()));

    [Fact]
    public void PromptOnlyIncludesBoundedApprovedSpellings()
    {
        var p = new Preferences { Words = [new("飞云", "FlyCloud"), new("二", "A,B"), new("甲", "<control>"), new("乙", "1234")] };
        var terms = SpeechVocabulary.Hotwords(p, WritingStyle.Natural).Split(',');
        Assert.Contains("FlyCloud", terms);
        Assert.Contains("GitHub", terms);
        Assert.DoesNotContain("飞云", terms);
        Assert.DoesNotContain("A", terms);
        Assert.DoesNotContain("<control>", terms);
        Assert.DoesNotContain("1234", terms);
        Assert.Empty(SpeechVocabulary.Hotwords(p, WritingStyle.Verbatim));
        Assert.Empty(SpeechVocabulary.Hotwords(p with {TechnicalTerms = false}, WritingStyle.Chat));
        var many = p with { Words = Enumerable.Range(0, 150).Select(i => new WordRule(i.ToString(), "甲" + (char)('一' + i))).ToArray() };
        var recent = SpeechVocabulary.Hotwords(many, WritingStyle.Chat).Split(',');
        Assert.Contains(many.Words[^1].Written, recent);
        Assert.DoesNotContain(many.Words[0].Written, recent);
    }
}
