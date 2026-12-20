using Keyless.Core;

namespace Keyless.Tests;

public sealed class PreferencesTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("keyless-tests").FullName;
    private string FilePath => Path.Combine(_folder, "settings.json");

    [Fact]
    public void PersistsSettingsAndPersonalSpellingsOnly()
    {
        var store = new PreferencesStore(FilePath);
        var defaults = store.Load(out var failed);
        Assert.False(failed);
        Assert.Equal(WritingStyle.Natural, defaults.Style);
        Assert.False(File.Exists(FilePath));
        store.Save(defaults);
        var prefs = defaults with
        {
            Device = "音频输入", Style = WritingStyle.Chat, Trigger = ActivationMode.Hold,
            Words = [new("吉特哈布", "GitHub")], InsertAtCursor = false
        };
        store.Save(prefs);
        var result = store.Load(out failed);
        Assert.False(failed);
        Assert.Equal(prefs.Words, result.Words);
        Assert.Equal(prefs.SharedNames, result.SharedNames);
        Assert.Equal(prefs, result with { Words = prefs.Words, SharedNames = prefs.SharedNames });
        Assert.Single(Directory.GetFiles(_folder));
        Assert.DoesNotContain("transcript", File.ReadAllText(FilePath), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void NewUsersGetSceneDefaultsAndUpgradesKeepChoices()
    {
        var store = new PreferencesStore(FilePath);
        var fresh = store.Load(out _);
        Assert.Equal(WritingStyle.Chat, fresh.StyleFor("Weixin"));
        Assert.Equal(WritingStyle.Verbatim, fresh.StyleFor("Code"));
        Assert.Equal(WritingStyle.Natural, fresh.StyleFor("WINWORD"));
        Assert.False(fresh.LearnSelection);
        File.WriteAllText(FilePath, """{"WeChatStyle":false,"WordStyle":false,"EditorStyle":false}""");
        var migrated = store.Load(out var error);
        Assert.False(error);
        Assert.Equal(AppTheme.Light, migrated.Theme);
        Assert.Equal(CapsuleStyle.Porcelain01, migrated.Capsule);
        Assert.Equal(CapsuleColor.White, migrated.CapsuleTone);
        Assert.Equal(WritingStyle.Natural, migrated.StyleFor("Weixin"));
        Assert.Equal(WritingStyle.Natural, migrated.StyleFor("Code"));
        store.Save(migrated.WithEnding(Scene.Document, SentenceEnd.KeepPeriod) with
        {
            Theme = AppTheme.Dark,
            Capsule = CapsuleStyle.Slim08,
            CapsuleTone = CapsuleColor.Black
        });
        var loaded = store.Load(out _);
        Assert.Equal(SentenceEnd.KeepPeriod, loaded.Ending(Scene.Document));
        Assert.Equal(AppTheme.Dark, loaded.Theme);
        Assert.Equal(CapsuleStyle.Slim08, loaded.Capsule);
        Assert.Equal(CapsuleColor.Black, loaded.CapsuleTone);
    }

    [Theory]
    [InlineData("{")]
    [InlineData("null")]
    [InlineData("""{"Words":null}""")]
    [InlineData("""{"Words":[null]}""")]
    [InlineData("""{"Style":-1}""")]
    [InlineData("""{"Shortcut":"missing"}""")]
    public void DamagedFileIsNotRewrittenOnLaunch(string bad)
    {
        File.WriteAllText(FilePath, bad);
        var prefs = new PreferencesStore(FilePath).Load(out var recovered);
        Assert.True(recovered);
        Assert.Equal(Shortcut.CtrlAltSpace, prefs.Shortcut);
        Assert.Equal(bad, File.ReadAllText(FilePath));
    }

    public void Dispose()
    {
        if (File.Exists(FilePath)) File.Delete(FilePath);
        Directory.Delete(_folder);
    }
}
