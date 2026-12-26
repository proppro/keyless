using Keyless.Core;

namespace Keyless.Tests;

public sealed class ActivitySafetyTests
{
    private static readonly DateOnly Day = new(2026, 11, 7);

    [Fact]
    public async Task ConcurrentRecordsDoNotDisappear()
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            string file = Path.Combine(folder.FullName, "daily.json");
            var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var tasks = Enumerable.Range(0, 8).Select(async _ =>
            {
                var store = new DictationStatsStore(file);
                await start.Task;
                int written = 0;
                for (int i = 0; i < 12; i++)
                    if (store.Record(Day, 10, TimeSpan.FromSeconds(1))) written++;
                return written;
            }).ToArray();
            start.SetResult();
            int confirmed = (await Task.WhenAll(tasks)).Sum();
            var actual = new DictationStatsStore(file).Load(Day)![Day];
            Assert.True(confirmed == 96 && actual == new DictationDay(960, 96000, 96),
                $"Expected 96 sessions, confirmed {confirmed}, stored {actual.Sessions}");
            Assert.Single(folder.EnumerateFiles());
        }
        finally { folder.Delete(true); }
    }

    [Fact]
    public void InvalidAggregateCannotPoisonPreviousDays()
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            var store = new DictationStatsStore(Path.Combine(folder.FullName, "daily.json"));
            Assert.True(store.Record(Day, 40, TimeSpan.FromMilliseconds(800)));
            Assert.False(store.Record(Day, 100_000_000, TimeSpan.FromSeconds(1)));
            Assert.False(store.Record(Day.AddDays(1), 10, TimeSpan.FromDays(3)));
            Assert.Equal(new DictationDay(40, 800, 1), store.Load(Day)![Day]);
        }
        finally { folder.Delete(true); }
    }

    [Fact]
    public void InvalidationHandlesReplacementDeletionMidnightAndCorruption()
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            string file = Path.Combine(folder.FullName, "daily.json");
            var store = new DictationStatsStore(file);
            var earlier = store.Load(Day)!;
            Assert.True(store.Record(Day, 4, TimeSpan.FromSeconds(1)));
            var fresh = store.Load(Day)!;
            Assert.Equal(0, earlier[Day].Sessions);
            Assert.True(new DictationStatsStore(file).Record(Day, 6, TimeSpan.FromSeconds(1)));
            Assert.Equal(4, fresh[Day].Characters);
            Assert.Equal(10, store.Load(Day)![Day].Characters);
            Assert.Equal(0, store.Load(Day.AddDays(1))!.Total(1).Sessions);
            File.WriteAllText(file, "broken");
            Assert.Null(store.Load(Day));
            File.Delete(file);
            Assert.Equal(0, store.Load(Day)![Day].Sessions);
        }
        finally { folder.Delete(true); }
    }
}
