using System.Text.Json;
using Keyless.Core;

namespace Keyless.Tests;

public sealed class PersonalLibraryTests
{
    private const string Source = "今天下午2点评审";
    private const string Answer = "今天 2 点过一下方案。";
    private static readonly DictationPlan Local = new(Source, ReviewReason.None);
    private static readonly PersonalLibrary Saved = new PersonalLibrary().Remember(Source, Answer, Scene.Chat, WritingStyle.Chat);

    [Fact]
    public void OnlySameWordsSceneAndModeGiveAReviewableSuggestion()
    {
        var match = Saved.Recall(Local, "  " + Source, Scene.Chat, WritingStyle.Chat);
        Assert.Equal(new DictationPlan(Answer, ReviewReason.Memory), match);
        Assert.Same(Local, Saved.Recall(Local, Source, Scene.Document, WritingStyle.Chat));
        Assert.Same(Local, Saved.Recall(Local, Source, Scene.Chat, WritingStyle.Natural));
        Assert.Same(Local, Saved.Recall(Local, Source, Scene.Chat, WritingStyle.Verbatim));
        Assert.Same(Local, Saved.Recall(Local, Source + "？", Scene.Chat, WritingStyle.Chat));
        Assert.Same(Local, Saved.Recall(Local, Source.Replace('2', '3'), Scene.Chat, WritingStyle.Chat));
        Assert.Same(Local, (Saved with { Paused = true }).Recall(Local, Source, Scene.Chat, WritingStyle.Chat));
        Assert.Same(Local, (Saved with { Phrases = [] }).Recall(Local, Source, Scene.Chat, WritingStyle.Chat));
    }

    [Theory]
    [InlineData(ReviewReason.Correction)]
    [InlineData(ReviewReason.List)]
    [InlineData(ReviewReason.Online)]
    public void NeverOverrideAReview(ReviewReason reason)
    {
        var plan = Local with { Review = reason };
        Assert.Same(plan, Saved.Recall(plan, Source, Scene.Chat, WritingStyle.Chat));
    }

    [Fact]
    public void UpdateReplacesOnlyTheMatchingScope()
    {
        var updated = Saved.Remember(Source, "另一种", Scene.General, WritingStyle.Chat)
            .Remember(Source, "新的", Scene.Chat, WritingStyle.Chat);
        Assert.Equal(2, updated.Phrases.Length);
        Assert.Equal("新的", updated.Phrases[0].Preferred);
        Assert.Equal("另一种", updated.Phrases[1].Preferred);
        Assert.Equal(Answer, Assert.Single(Saved.Phrases).Preferred);
    }

    [Fact]
    public void MemoryIsDeliberateBoundedAndSingleLine()
    {
        foreach (var input in new[] { "字", new string('文', 513), Answer, "两行\n字", "" })
            Assert.Throws<ArgumentException>(() => Saved.Remember(input, Answer, Scene.General, WritingStyle.Natural));
        Assert.Throws<ArgumentException>(() => Saved.Remember(Source, Answer, Scene.Chat, WritingStyle.Verbatim));
        var full = new PersonalLibrary();
        for (int i = 0; i < PersonalLibrary.PhraseLimit; ++i)
            full = full.Remember("词" + i, Answer, Scene.Chat, WritingStyle.Chat);
        Assert.Throws<ArgumentException>(() => full.Remember(Source, Answer, Scene.Chat, WritingStyle.Chat));
        Assert.Equal(PersonalLibrary.PhraseLimit, full.Remember("词0", "更新", Scene.Chat, WritingStyle.Chat).Phrases.Length);
    }

    [Fact]
    public void HistoryIsOptInBoundedAndExcludedFromExport()
    {
        Assert.Same(Saved, Saved.Record("谁", "我", Scene.General, WritingStyle.Chat));
        var book = Saved.WithHistory(true);
        for (int i = 0; i < 56; i++)
            book = book.Record("私密", "内容" + i, Scene.General, WritingStyle.Natural);
        Assert.Equal(50, book.History.Length);
        Assert.Equal("内容55", book.History[0].Text);
        Assert.Equal("内容6", book.History[^1].Text);
        Assert.Same(book, book.Record(new string('长', 8001), "内容", Scene.General, WritingStyle.Chat));
        Assert.Empty(book.WithHistory(false).History);
        Assert.Single(book.WithHistory(false).Phrases);
        var line = JsonSerializer.Deserialize<Dictionary<string, string>>(Assert.Single(book.ExportExamples()))!;
        Assert.Equal(4, line.Count);
        Assert.Equal(Source, line["input"]);
        Assert.Equal(Answer, line["output"]);
        Assert.Equal("Chat", line["scene"]);
        Assert.Equal("Chat", line["style"]);
    }

    [Fact]
    public void OnlyProtectedBytesReachDiskAndFailedWritesLeavePriorData()
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            var path = new PreferencesStore(Path.Combine(dir.FullName, "settings.json")).LibraryPath;
            byte[] copy = [];
            var store = new LibraryStore(path, plain => { copy = plain.ToArray(); return [11, 22]; },
                bytes => { Assert.Equal(new byte[] { 11, 22 }, bytes); return copy.ToArray(); });
            Assert.Empty(store.Load().Phrases);
            store.Save(Saved);
            Assert.Equal(new byte[] { 11, 22 }, File.ReadAllBytes(path));
            var broken = new LibraryStore(path, _ => throw new IOException(), _ => throw new InvalidDataException());
            Assert.Throws<IOException>(() => broken.Save(Saved));
            Assert.Throws<InvalidDataException>(() => broken.Load());
            Assert.Single(dir.EnumerateFiles());
            Assert.Equal(Saved.Phrases, store.Load().Phrases);
            store.Save(new());
            Assert.False(File.Exists(path));
        }
        finally { dir.Delete(true); }
    }

    [Theory]
    [InlineData("嗯，明天下午三点，不对，四点开会，大家提前看一下新设计。", "明天下午四点开会，大家提前看一下新设计。")]
    [InlineData("我们定在周五上午9点半，说错了，是10点见面。", "我们定在周五上午10点见面。")]
    [InlineData("下午三点不对四点半开会", "下午四点半开会")]
    public void ExplicitSpokenTimeChangeKeepsTheOriginalForReview(string input, string expected)
    {
        var plan = DictationPlan.Create(new(), new Writing([], true), input, WritingStyle.Natural, Scene.General);
        Assert.Equal(new DictationPlan(expected, ReviewReason.Correction), plan);
        var untouched = DictationPlan.Create(new(), new Writing([]), input, WritingStyle.Verbatim, Scene.General);
        Assert.Equal(new DictationPlan(input, ReviewReason.None), untouched);
    }

    [Theory]
    [InlineData("不要三点，不对，四点开会。")]
    [InlineData("三点开会，不对，四点出发。")]
    [InlineData("三点五，不对，四点五万元。")]
    [InlineData("三点，不对，四点五元。")]
    [InlineData("三点，四点开会。")]
    [InlineData("明天25点，不对，四点开会。")]
    public void AmbiguousTimesRemainIntact(string input) => Assert.Equal(input, Revision.Correct(input));

    [Fact]
    public void SkipAnExtraCloudRoundTripForShortReplies()
    {
        Assert.False(DictationTiming.ShouldPolish("好的，马上到。"));
        Assert.True(DictationTiming.ShouldPolish("不对，周末见。"));
        Assert.True(DictationTiming.ShouldPolish("我们明天下午再确定正式上线的具体时间。"));
    }
}
