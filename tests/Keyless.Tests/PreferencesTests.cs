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
        Assert.Equal(prefs, result with { Words = prefs.Words });
        Assert.Single(Directory.GetFiles(_folder));
        Assert.DoesNotContain("transcript", File.ReadAllText(FilePath), StringComparison.OrdinalIgnoreCase);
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
