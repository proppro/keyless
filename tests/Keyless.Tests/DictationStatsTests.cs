using Keyless.Core;

namespace Keyless.Tests;

public sealed class DictationStatsTests
{
    private static readonly DateOnly Today = new(2028, 3, 2);

    [Theory]
    [InlineData("打字 1，Keyless！", 10)]
    [InlineData("，。…… 👋\n", 0)]
    [InlineData("𠮷野家", 3)]
    public void CountsLettersAndDigitsWithoutPunctuation(string text, int expected) =>
        Assert.Equal(expected, DictationStats.CountCharacters(text));

    [Fact]
    public void UsesCalendarDaysAcrossLeapDayAndExcludesFutureData()
    {
        var days = new Dictionary<DateOnly, DictationDay>();
        foreach (int offset in new[] { -365, -364, -9, -8, -7, -6, -2, -1, 1 })
            days[Today.AddDays(offset)] = new DictationDay(100, 30000, 1);
        var stats = new DictationStats(days, Today);
        Assert.Equal((7, 2, 4), stats.Activity());
        Assert.Equal(new DictationDay(300, 90000, 3), stats.Total(7));
        Assert.Equal(600, stats.Total(30).Characters);
        Assert.Equal(7, stats.Total(365).Sessions);
        Assert.Equal(0, new DictationStats(days, Today.AddDays(4)).Activity().Current);
    }

    [Fact]
    public void AggregatesDurationsForSpeedAndClampsTimeSaved()
    {
        var total = new DictationDay(120, 30000, 1) + new DictationDay(60, 90000, 1);
        Assert.Equal(90, total.PerMinute);
        Assert.Equal(1, total.SavedMinutes);
        Assert.Equal(0, new DictationDay(10, 30000, 1).SavedMinutes);
        Assert.Equal(0, default(DictationDay).PerMinute);
    }

    [Fact]
    public void PersistsDailyTotalsAndPreservesUnreadableFiles()
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var path = Path.Combine(directory.FullName, "daily.json");
            var store = new DictationStatsStore(path);
            Assert.Equal((0, 0, 0), store.Load(Today)!.Activity());
            Assert.False(store.Record(Today, 0, TimeSpan.FromSeconds(1)));
            Assert.True(store.Record(Today.AddDays(-365), 5, TimeSpan.FromSeconds(1)));
            Assert.True(store.Record(Today, 30, TimeSpan.FromSeconds(10)));
            Assert.True(store.Record(Today, 20, TimeSpan.FromSeconds(8)));
            var stats = new DictationStatsStore(path).Load(Today)!;
            Assert.Equal(new DictationDay(50, 18000, 2), stats.Total(366));
            Assert.Equal((1, 1, 1), stats.Activity());
            File.WriteAllText(path, "broken");
            Assert.Null(store.Load(Today));
            Assert.False(store.Record(Today, 20, TimeSpan.FromSeconds(8)));
            Assert.Equal("broken", File.ReadAllText(path));
        }
        finally { directory.Delete(true); }
    }
}
