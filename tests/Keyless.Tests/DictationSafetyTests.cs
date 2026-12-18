using Keyless.Core;

namespace Keyless.Tests;

public class DictationSafetyTests
{
    [Fact]
    public async Task BoundedCaptureSurvivesADelayedDecoder()
    {
        var queue = new PcmQueue(DictationTiming.CaptureFrames);
        int frames = DictationTiming.RecordingSeconds * 1000 / DictationTiming.FrameMilliseconds;
        for (int i = 0; i < frames; i++)
            queue.Push(BitConverter.GetBytes((short)i));
        queue.Complete();
        int count = 0;
        await foreach (var samples in queue.Read())
            Assert.Equal(count++ / 32768f, Assert.Single(samples));
        Assert.Equal(frames, count);
    }

    [Fact]
    public void SlowRecognitionGetsAPreviewInsteadOfAnErrorOrLateKeystrokes()
    {
        var elapsed = TimeSpan.FromSeconds(16);
        Assert.NotNull(DictationTiming.Timeout(false, elapsed, elapsed));
        Assert.Null(DictationTiming.Timeout(true, elapsed, elapsed));
        Assert.False(DictationTiming.CanInsert(elapsed));
        Assert.False(DictationTiming.CanInsert(TimeSpan.FromSeconds(10)));
        Assert.True(DictationTiming.CanInsert(TimeSpan.FromSeconds(9)));
        Assert.Null(DictationTiming.Timeout(true, TimeSpan.FromMinutes(2), elapsed));
        Assert.NotNull(DictationTiming.Timeout(true, TimeSpan.FromMinutes(2), TimeSpan.FromMinutes(1)));
    }

    [Theory]
    [InlineData("第一组以外的数字。12。34。")]
    [InlineData("转账。12。34。")]
    [InlineData("转账。三。十万。")]
    [InlineData("可以。不。要取消。")]
    [InlineData("这个文件先别删除")]
    [InlineData("把这封邮件发给未签约客户")]
    public void DoNotReinterpretSeparatedNumbersOrNegation(string raw) =>
        Assert.Equal(raw, DictationPunctuation.Restore(raw, _ => throw new Exception()));

    [Theory]
    [InlineData("把代码提交到data仓库。", "把代码提交到 GitHub 仓库。")]
    [InlineData("请检查 Data Hub 上的 API 文档。", "请检查 GitHub 上的 API 文档。")]
    [InlineData("我用 Python 写了一个 Python 搅拌。", "我用 Python 写了一个 Python 脚本。")]
    public void SpellingHintsDoNotChangeTheDeliveredText(string raw, string corrected)
    {
        var p = new Preferences();
        var plan = DictationPlan.Create(p, new Writing([], true), raw, p.Style, Scene.General);
        Assert.Equal(raw, plan.Text);
        Assert.Equal(corrected, TermHint.Suggest(plan.Text, p, p.Style)?.Preview);
        Assert.Empty(p.Words);
        Assert.Null(TermHint.Suggest(raw, p, WritingStyle.Verbatim));
        Assert.Null(TermHint.Suggest(raw, p with { TechnicalTerms = false }, p.Style));
    }

    [Theory]
    [InlineData("请打开 Data Hub。")]
    [InlineData("data 仓库备份完毕")]
    [InlineData("提交到data仓库，检查data仓库。")]
    [InlineData("请检查data仓库/README.md")]
    [InlineData("发给他。")]
    [InlineData("请打开地图。")]
    public void NoHintForUnclearOrRepeatedTerms(string text) =>
        Assert.Null(TermHint.Suggest(text, new(), WritingStyle.Natural));

    [Fact]
    public void AConfirmedProjectNameSuppressesTheHint()
    {
        var p = new Preferences { Words = [new("数据", "Data")] };
        Assert.Null(TermHint.Suggest("提交到data仓库。", p, p.Style));
    }

    [Fact]
    public void SelectedSplitNameCanBeRememberedButPartialEditsCannot()
    {
        const string source = "请打开Fly Cloud项目";
        var p = new Preferences();
        var suggestion = Learning.Propose(p, source, p.Style, Scene.General, source, "请打开SkyBox项目", (3, 9));
        Assert.Equal(new WordRule("Fly Cloud", "SkyBox"), Assert.Single(suggestion!.Next.Words));
        Assert.Null(Learning.Propose(p, source, p.Style, Scene.General, source, "请打开SkyBox文档", (3, 9)));
    }

    [Fact]
    public void UpdatingAnOldWordMovesItBackIntoTheHotwordList()
    {
        var p = new Preferences { Words = [new("飞云", "CloudSky"),
            .. Enumerable.Range(0, 10).Select(i => new WordRule("别名" + i, "甲" + (char)('一' + i)))] };
        Assert.DoesNotContain("CloudSky", SpeechVocabulary.Hotwords(p, p.Style));
        var updated = Learning.Propose(p, "打开飞云", p.Style, Scene.General, "打开CloudSky", "打开NewCloud");
        Assert.Equal("NewCloud", updated!.Next.Words[^1].Written);
        Assert.Contains("NewCloud", SpeechVocabulary.Hotwords(updated.Next, p.Style));
        Assert.Equal("CloudSky", p.Words[0].Written);
    }
}
