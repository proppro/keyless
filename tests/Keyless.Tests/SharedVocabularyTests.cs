using Keyless.Core;
using System.Text.Json;

namespace Keyless.Tests;

public sealed class SharedVocabularyTests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.UnixEpoch.AddDays(200);
    private static readonly AppContextInfo Dev = AppContextInfo.For("Codex");
    private static SharedVocabulary Start => SharedVocabulary.Empty with { Enabled = true };
    private static SharedVocabulary Learn(string from, string to, int count = 3)
    {
        var v = Start;
        for (int i = 0; i < count; i++) v = v.Observe(Dev, from, to, Now, []);
        return v;
    }

    [Theory]
    [InlineData("QQ")]
    [InlineData("Weixin")]
    [InlineData("Feishu")]
    [InlineData("Discord")]
    [InlineData("chrome")]
    [InlineData("msedge")]
    [InlineData("unknown")]
    public void NoCollectionOutsideKnownEditors(string app)
    {
        var context = AppContextInfo.For(app);
        var book = Learn("项目Orbit Box", "项目OrbitBox") with { ShareHotwords = true };
        Assert.False(context.CanLearn);
        Assert.Same(book, book.Observe(context, "删除本段", "随便修改", Now, []));
        Assert.Empty(book.Hotwords(context, Now));
        Assert.Equal("OrbitBox", Assert.Single(book.Rules(context, "Orbit Box", Now, [], [])).Written);
    }

    [Fact]
    public void ShareAcrossEditorsAndRespectExplicitRules()
    {
        var other = AppContextInfo.For("Antigravity");
        var book = Learn("打开吉米妮", "打开Gemini", 2);
        Assert.Empty(book.Rules(other, "吉米妮", Now, [], []));
        book = book.Observe(Dev, "打开吉米妮", "打开Gemini", Now, []);
        var rules = book.Rules(other, "吉米妮", Now, [], []);
        Assert.Equal("Gemini", new Writing(rules, true).ApplyDictionary("吉米妮"));
        Assert.Empty(book.Rules(other, "吉米妮", Now, [new("吉米妮", "手动")], []));
        Assert.Empty(book.Rules(other, "吉米妮", Now, [], [new("纠错", "吉米妮", "手动")]));
        Assert.Empty(book.Rules(AppContextInfo.For("winword"), "吉米妮", Now, [], []));
        Assert.Single(book.Rules(AppContextInfo.For("winword"), "大模型吉米妮", Now, [], []));
        Assert.Empty(book.Hotwords(other, Now));
        Assert.Contains("Gemini", (book with { ShareHotwords = true }).Hotwords(other, Now));
        Assert.Empty((book with { Enabled = false }).Rules(other, "吉米妮", Now, [], []));
    }

    [Fact]
    public void OnlyStoreTermsAndUseProjectAndRecentContext()
    {
        var v = Learn("在Nova项目里打开菲格玛", "在Nova项目里打开Figma");
        var word = AppContextInfo.For("winword");
        Assert.Single(v.Rules(word, "菲格玛", Now.AddMinutes(20), [], []));
        Assert.Empty(v.Rules(word, "菲格玛", Now.AddMinutes(31), [], []));
        Assert.Empty(v.Rules(word, "Luna项目使用菲格玛", Now, [], []));
        Assert.Single(v.Rules(word, "Nova使用菲格玛", Now.AddDays(50), [], []));
        var json = JsonSerializer.Serialize(v);
        Assert.DoesNotContain("里打开", json);
        Assert.Equal("Nova", Assert.Single(JsonSerializer.Deserialize<SharedVocabulary>(json)!.Entries.Single().Projects));
    }

    [Fact]
    public void ReliableSpellingTravelsButAmbiguousNamesNeedContext()
    {
        var word = AppContextInfo.For("winword");
        var names = Learn("打开anti gravity", "打开Antigravity");
        Assert.Single(names.Rules(word, "anti gravity", Now, [], []));
        var brands = Learn("打开edge", "打开Edge");
        Assert.Empty(brands.Rules(Dev, "the edge of the desk", Now, [], []));
        Assert.Single(brands.Rules(Dev, "用edge打开仓库", Now, [], []));
    }

    [Fact]
    public void UsageNeverConfirmsAndReverseEditReducesConfidence()
    {
        var book = Learn("打开OrbitBox", "打开OrbitBox", 20);
        Assert.Equal(20, Assert.Single(book.Entries).Uses);
        Assert.Empty(book.Rules(Dev, "OrbitBox", Now, [], []));
        book = Learn("打开Orbit Box", "打开OrbitBox");
        Assert.True(Assert.Single(book.Entries).Confirmed);
        book = book.Observe(Dev, "打开OrbitBox", "打开Orbit Box", Now, []);
        Assert.False(Assert.Single(book.Entries).Confirmed);
        Assert.Empty(book.Rules(Dev, "Orbit Box", Now, [], []));
    }

    [Theory]
    [InlineData("请打开key less。", "请打开Keyless。", "key less", "Keyless")]
    [InlineData("请打开吉米妮。", "请打开Gemini。", "吉米妮", "Gemini")]
    [InlineData("检查Key版本", "检查Keyless版本", "Key", "Keyless")]
    [InlineData("使用Keyles", "使用Keyless", "Keyles", "Keyless")]
    public void ExtractOnlyChangedWord(string before, string after, string heard, string word) =>
        Assert.Equal(new WordRule(heard, word), DictationChange.Extract(before, after));

    [Theory]
    [InlineData("密码Orbit Box", "密码OrbitBox")]
    [InlineData("请检查https://OrbitBox", "请检查https://Orbitbox")]
    [InlineData("请检查OrbitBox", "")]
    [InlineData("检查OrbitBox", "文档被整个改写")]
    [InlineData("请修改Code和Word", "请修改CODE和WORD")]
    [InlineData("hello", "world")]
    public void RejectUnrelatedOrSensitiveChanges(string before, string after)
    {
        Assert.Null(DictationChange.Extract(before, after));
        var v = Start;
        Assert.Same(v, v.Observe(Dev, before, after, Now, []));
    }

    [Fact]
    public void AnchorsSurviveMultipleEditsAndRejectAmbiguity()
    {
        var a = DictationAnchor.Capture("Keyless，检查Key", "版本", "Key", true, true)!;
        Assert.Equal("Keyless", a.Locate("Keyless，检查Keyless版本", true, true));
        Assert.Equal("Keyles", a.Locate("Keyless，检查Keyles版本", true, true));
        Assert.Null(a.Locate("Keyless，检查Keyless版本版本", true, true));
        Assert.Null(a.Locate("检查Keyless版本", true, true));
        Assert.Null(a.Locate("", true, true));
        Assert.Null(DictationAnchor.Capture("其他输入", "", "Keyless", true, true));
        var b = DictationAnchor.Capture("key less", "", "key less", true, true)!;
        Assert.Equal("Keyless", b.Locate("Keyless", true, true));
        Assert.Null(b.Locate("Keyless", false, true));
    }
}
