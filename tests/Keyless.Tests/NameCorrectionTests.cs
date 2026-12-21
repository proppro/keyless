using System.Text.Json;
using Keyless.Core;

namespace Keyless.Tests;

public sealed class NameCorrectionTests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.UtcNow;
    private static readonly AppContextInfo Dev = AppContextInfo.For("Codex");
    private static readonly SharedVocabulary On = SharedVocabulary.Empty with { Enabled = true };
    private static NameCorrection Fix(string text, SharedVocabulary? book = null, string process = "codex") =>
        (book ?? SharedVocabulary.Empty).ResolveNames(AppContextInfo.For(process), text, Now, [], []);

    [Theory]
    [InlineData("killers")]
    [InlineData("Killers")]
    [InlineData("Kelis")]
    [InlineData("Keylis")]
    [InlineData("KILLERS")]
    [InlineData("Kyliss")]
    [InlineData("基勒斯")]
    [InlineData("奇里斯")]
    public void SoftwareNameWorksWithoutLearningOrGpt(string alias)
    {
        var fix = Fix($"帮我优化一下 {alias} 的前端代码。");
        Assert.Equal("帮我优化一下 Keyless 的前端代码。", fix.Text);
        Assert.Equal("Keyless", Assert.Single(fix.Applied).Written);
        Assert.Equal(new WordRule(alias, "Keyless"), DictationChange.Extract("使用" + alias, "使用Keyless"));
    }

    [Theory]
    [InlineData("我最近很喜欢 The Killers 这个乐队。")]
    [InlineData("帮我更新The Killers的主页代码")]
    [InlineData("The Killers project")]
    [InlineData("帮我修改 killers 的演唱会页面")]
    [InlineData("killers")]
    [InlineData("开发的时候把 Keyless 识别成 killers")]
    [InlineData("The serial killers escaped.")]
    [InlineData("我想听 Kelis 的歌曲")]
    [InlineData("修复 my_killers、killers.exe 和 killers-test")]
    [InlineData("项目地址是 https://github.com/me/killers")]
    [InlineData("更新 killers@example.com 项目")]
    [InlineData("代码里写的是“killers”")]
    [InlineData("密码 killers 更新项目")]
    [InlineData("帮我优化一下 Keyless 的前端代码。")]
    public void AmbiguousOrLiteralTokensRemainIntact(string text)
    {
        var result = Fix(text);
        Assert.Equal(text, result.Text);
        Assert.Null(result.Review);
    }

    [Fact]
    public void RepeatedWordResolvedPerOccurrenceAndUserOverrideRespected()
    {
        const string text = "更新 killers 的代码，同时播放 The Killers 的歌。";
        Assert.Equal("更新 Keyless 的代码，同时播放 The Killers 的歌。", Fix(text).Text);
        Assert.Equal(text, On.ResolveNames(Dev, text, Now, [new("killers", "其他")], []).Text);
        Assert.Equal(text, On.ResolveNames(Dev, text, Now, [], [new("纠错", "killers", "其他")]).Text);
    }

    [Fact]
    public void ReverseEditStopsAutomaticCorrectionEvenForBuiltInName()
    {
        var v = On.Observe(Dev, "更新 Keyless 项目", "更新 killers 项目", Now, []);
        Assert.True(Assert.Single(v.Entries).Suppressed);
        Assert.Equal("更新 killers 项目", Fix("更新 killers 项目", v).Text);
        Assert.Empty(v.Rules(Dev, "更新 Keyless 项目", Now, [], []));
    }

    [Fact]
    public void DifferentPronunciationAliasesCountTogetherAndGeneralizeOnlyAfterEvidence()
    {
        var v = On.Observe(Dev, "检查 Fonix", "检查 Phonix", Now, [])
            .Observe(Dev, "检查 Fonyx", "检查 Phonix", Now, []);
        Assert.Equal("开发 Fonnix 项目", Fix("开发 Fonnix 项目", v).Text);
        v = v.Observe(Dev, "检查 Phonyx", "检查 Phonix", Now, []);
        var group = Assert.Single(v.Groups());
        Assert.Equal("已学习", group.Label);
        Assert.Equal(3, group.Items.Length);
        Assert.Contains("Fonyx", group.Detail);
        Assert.Equal("开发 Phonix 项目", Fix("开发 Fonnix 项目", v, "antigravity").Text);
        Assert.Empty(v.Hotwords(Dev, Now));
        Assert.DoesNotContain("Phonix", v.SpeechWeights(Dev, Now));
        v = v with { ShareHotwords = true };
        Assert.Equal("Phonix", Assert.Single(v.Hotwords(Dev, Now)));
        Assert.Equal(4, v.SpeechWeights(Dev, Now)["Phonix"]);
        Assert.Equal(3, v.SpeechWeights(Dev, Now.AddDays(8))["Phonix"]);
        Assert.DoesNotContain("Phonix", v.SpeechWeights(AppContextInfo.For("qq"), Now));
    }

    [Fact]
    public void LearnedKillersDoesNotCreateAGlobalReplacement()
    {
        var v = On;
        for (int i = 0; i < 3; i++) v = v.Observe(Dev, "killers", "Keyless", Now, []);
        Assert.Single(v.Entries, e => e.Confirmed);
        Assert.Equal("Keyless", Fix("killers", v).Text);
        Assert.Equal("播放 The Killers", Fix("播放 The Killers", v).Text);
        Assert.Empty(v.Rules(Dev, "播放 The Killers", Now, [], []));
    }

    [Fact]
    public void QwenGetsCanonicalTermsAndNoPersonalHintsWithoutOptIn()
    {
        var qwen = new QwenRealtime("ws-123", "demo", false);
        var prefs = new Preferences { SessionWeights = On.SpeechWeights(Dev, Now) };
        Assert.Equal(4, qwen.Hotwords(prefs, WritingStyle.Natural)["Keyless"]);
        Assert.Equal(2, qwen.Hotwords(new(), WritingStyle.Natural)["Keyless"]);
        Assert.Empty(qwen.Hotwords(prefs, WritingStyle.Verbatim));
        Assert.DoesNotContain("killers", qwen.Hotwords(prefs, WritingStyle.Natural));
        Assert.DoesNotContain("SessionWeights", JsonSerializer.Serialize(prefs));
    }

    [Fact]
    public void ShortProjectContextExpiresAndNeverComesFromMessenger()
    {
        var recent = On.Observe(Dev, "开发Keyless项目", "开发Keyless项目", Now, []);
        Assert.Equal("Keyless", Fix("killers", recent).Text);
        Assert.Equal("killers", recent.ResolveNames(Dev, "killers", Now.AddMinutes(31), [], []).Text);
        Assert.Equal("killers", Fix("killers", recent, "Weixin").Text);
        Assert.Equal("killers", Fix("killers", recent with { Enabled = false }).Text);
    }

    [Theory]
    [InlineData("使用基乐斯开发软件", "使用Keyless开发软件")]
    [InlineData("让吉米妮检查代码", "让Gemini检查代码")]
    [InlineData("让扣得克斯检查项目", "让Codex检查项目")]
    [InlineData("重构 Antigraviti 的界面", "重构 Antigravity 的界面")]
    public void MultipleBuiltInProducts(string text, string expected) => Assert.Equal(expected, Fix(text).Text);

    [Fact]
    public void ReviewCanOnlyChangeTheSingleSuggestedWord()
    {
        const string draft = "请帮我打开 killers 3 次";
        var c = Fix(draft, process: "winword");
        Assert.Equal(new WordRule("killers", "Keyless"), c.Review);
        Assert.Equal(draft, c.Text);
        Assert.True(c.Accept(draft, draft, false, []));
        Assert.True(c.Accept(draft, "请帮我打开 Keyless 3 次", false, []));
        Assert.False(c.Accept(draft, "请帮我打开 Keyless 4 次", false, []));
        Assert.False(c.Accept(draft, "请帮我打开 Gemini 3 次", false, []));
        var fix = Fix("检查 killers 代码");
        Assert.False(fix.Accept(fix.Text, "检查 keyless 代码", false, fix.ProtectedNames(fix.Text, [])));
    }
}
