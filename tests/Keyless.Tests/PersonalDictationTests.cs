using Keyless.Core;

namespace Keyless.Tests;

public sealed class PersonalDictationTests
{
    [Fact]
    public void RepeatedFocusIsNotAMoveAndTypingRequiresStableEvidence()
    {
        var start = new DictationField(FieldKind.Editable, [9, 1]);
        Assert.False(start.DifferentId([9, 1]));
        Assert.False(start.DifferentId(null));
        Assert.True(start.DifferentId([9, 2]));
        Assert.True(start.CanDeliver(new(FieldKind.Editable, [9, 1]), false));
        Assert.False(start.CanDeliver(new(FieldKind.Editable, [9, 2]), true));
        Assert.False(start.CanDeliver(new(FieldKind.Editable, null), true));
        Assert.False(start.CanDeliver(new(FieldKind.Password, [9, 1]), true));
        Assert.False(start.CanDeliver(new(FieldKind.ReadOnly, [9, 1]), true));
    }

    [Theory]
    [InlineData(FieldKind.Password, false, false, false)]
    [InlineData(FieldKind.Unavailable, false, false, false)]
    [InlineData(FieldKind.ReadOnly, true, false, false)]
    [InlineData(FieldKind.Opaque, true, false, true)]
    [InlineData(FieldKind.Editable, true, true, true)]
    public void SpeechAndDeliveryAreIndependent(FieldKind kind, bool listen, bool auto, bool paste)
    {
        var field = new DictationField(kind, null);
        Assert.Equal(listen, field.AllowsSpeech);
        Assert.Equal(auto, field.CanDeliver(field, false));
        Assert.Equal(paste, field.CanDeliver(field, true));
    }

    [Theory]
    [InlineData("打开anti gravity和gemini。", "打开 Antigravity 和 Gemini。")]
    [InlineData("让杰米尼检查anti-gravity。", "让 Gemini 检查 Antigravity。")]
    [InlineData("gemini.exe https://gemini.com/antigravity", "gemini.exe https://gemini.com/antigravity")]
    [InlineData("双子座和反重力", "双子座和反重力")]
    [InlineData("antigravityLab 与 geminix", "antigravityLab 与 geminix")]
    public void PreservesIdentifiersAndAmbiguousChinese(string raw, string expected) =>
        Assert.Equal(expected, new Writing([], true).ApplyDictionary(raw));

    [Fact]
    public void BothNamesAreSentAsRecognitionHintsEvenWithoutSharingPersonalWords()
    {
        var service = new QwenRealtime("ws-fixture", "stub", false);
        var terms = service.Hotwords(new Preferences { Words = [new("误听", "PrivateName")] }, WritingStyle.Natural);
        Assert.Equal(3, terms["Antigravity"]);
        Assert.Equal(3, terms["Gemini"]);
        Assert.DoesNotContain("PrivateName", terms.Keys);
    }

    [Theory]
    [InlineData("以后把吉米妮写成 Gemini")]
    [InlineData("当我说吉米妮的时候，请写成 Gemini")]
    [InlineData("吉米妮→Gemini")]
    [InlineData("吉米妮应该是Gemini。")]
    public void RequiresExplicitAgreement(string example)
    {
        Preferences saved = new();
        var dialog = new TeachingSession(saved, next => { saved = next; return null; });
        Assert.Contains("吉米妮 → Gemini", dialog.Say(example));
        Assert.Empty(saved.Words);
        Assert.Equal("Gemini", Assert.Single(dialog.OptionalNames));
        dialog.Say("好");
        Assert.Equal(new WordRule("吉米妮", "Gemini"), Assert.Single(saved.Words));
        Assert.Empty(saved.SharedNames);
        Assert.Equal("打开 Gemini。", new Writing(saved.Words, true).ApplyDictionary("打开吉米妮。"));
    }

    [Fact]
    public void ExplainsReviewAndUndoAndDoesNotStoreTheConversation()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            string path = Path.Combine(root.FullName, "settings.json");
            var file = new PreferencesStore(path);
            var dialog = new TeachingSession(new(), next => { file.Save(next); return null; });
            Assert.Contains("应该写成什么", dialog.Say("听成了云兔"));
            Assert.Contains("云兔 → CloudHop", dialog.Say("CloudHop"));
            Assert.False(File.Exists(path));
            dialog.Confirm(true);
            dialog.Say("也听成云图");
            dialog.Confirm(false);
            Assert.Contains("云图 → CloudHop", dialog.Say("查看"));
            Assert.Contains("打开 CloudHop", dialog.Say("试试打开云图"));
            var loaded = file.Load(out bool error);
            Assert.False(error);
            Assert.Equal(2, loaded.Words.Length);
            Assert.Equal("CloudHop", Assert.Single(loaded.SharedNames));
            var api = new QwenRealtime("ws-fixture", "stub", false);
            var terms = api.Hotwords(loaded, WritingStyle.Natural);
            Assert.Contains("CloudHop", terms.Keys);
            Assert.DoesNotContain("云图", terms.Keys);
            Assert.DoesNotContain("云兔", terms.Keys);
            Assert.DoesNotContain("试试", File.ReadAllText(path));
            dialog.Undo();
            Assert.Single(file.Load(out _).Words);
            dialog.Say("忘记 CloudHop");
            dialog.Confirm(false);
            Assert.Empty(file.Load(out _).Words);
            Assert.Empty(file.Load(out _).SharedNames);
        }
        finally { root.Delete(true); }
    }

    [Fact]
    public void MultiNameLearningUsesOnlyApprovedNamesAndSupportsRevocation()
    {
        Preferences saved = new() { Words = [new("机密", "SecretTerm")] };
        var dialog = new TeachingSession(saved, next => { saved = next; return null; });
        dialog.Say("我常用 Antigravity 和 Gemini。");
        Assert.Equal(["Antigravity", "Gemini"], dialog.OptionalNames);
        dialog.Confirm(true);
        Assert.Equal(["Antigravity", "Gemini"], saved.SharedNames);
        Assert.Equal("用 Antigravity 和 Gemini", saved.FinalizeDictation(new Writing(saved.Words, true),
            "用antigravity和gemini", Scene.General));
        dialog.Say("停止共享");
        dialog.Confirm(false);
        Assert.Empty(saved.SharedNames);
        Assert.Equal(3, saved.Words.Length);
    }

    [Fact]
    public void ChatPreferencesDontChangeQuestionsOrOtherApplications()
    {
        Preferences saved = new();
        var dialog = new TeachingSession(saved, next => { saved = next; return null; });
        dialog.Say("微信里不要加句号");
        dialog.Confirm(false);
        string Render(string name, string raw) => saved.FinalizeDictation(new Writing([], true), raw, Preferences.SceneFor(name));
        Assert.Equal("明天发", Render("Weixin", "明天发。"));
        Assert.Equal("明天发", Render("QQ", "明天发。"));
        Assert.Equal("明天发。", Render("Codex", "明天发。"));
        Assert.Equal("明天发？", Render("QQ", "明天发？"));
        dialog.Say("恢复默认句号");
        dialog.Confirm(false);
        Assert.Equal("明天发。", Render("QQ", "明天发。"));
    }

    [Fact]
    public void CorrectionsStayReviewableWhenSaveFailsAndCannotBeAutoShared()
    {
        bool fail = true;
        Preferences saved = new();
        var dialog = new TeachingSession(saved, next => { if (fail) return "失败"; saved = next; return null; });
        Assert.Contains("云图 → CloudHop", dialog.TeachEdit("打开云图。", "打开CloudHop。"));
        Assert.Equal("失败", dialog.Confirm(true));
        Assert.True(dialog.Pending);
        Assert.Empty(saved.Words);
        fail = false;
        dialog.Confirm(false);
        Assert.Empty(saved.SharedNames);
        dialog.Say("把云图写成 CloudRiver");
        dialog.Say("取消");
        Assert.Equal("CloudHop", Assert.Single(saved.Words).Written);
        dialog.Say("记住 sk-123-test-key");
        Assert.False(dialog.Pending);
        Assert.Empty(dialog.OptionalNames);
    }
}
