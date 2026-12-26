using System.Text;
using System.Text.Json;

namespace Keyless.Core;

public readonly record struct DictationDay(long Characters, long Milliseconds, int Sessions)
{
    public double PerMinute => Milliseconds > 0 ? Characters * 60000d / Milliseconds : 0;
    public const int TypingRate = 60;
    public double SavedMinutes => Math.Max(0, (double)Characters / TypingRate - Milliseconds / 60000d);

    public static DictationDay operator +(DictationDay a, DictationDay b) =>
        new(a.Characters + b.Characters, a.Milliseconds + b.Milliseconds, a.Sessions + b.Sessions);
}

public sealed class DictationStats(IReadOnlyDictionary<DateOnly, DictationDay> days, DateOnly today)
{
    public DateOnly Today => today;
    public DictationDay this[DateOnly day] => days.GetValueOrDefault(day);

    public DictationDay Total(int count)
    {
        DictationDay total = default;
        for (int i = 0; i < count; i++) total += this[today.AddDays(-i)];
        return total;
    }

    public (int Active, int Current, int Longest) Activity()
    {
        int active = 0, current = 0, longest = 0, run = 0;
        for (int i = 364; i >= 0; i--)
        {
            if (this[today.AddDays(-i)].Sessions == 0) { run = 0; continue; }
            active++;
            longest = Math.Max(longest, ++run);
            // Yesterday's streak is still open until today ends.
            if (i <= 1) current = run;
        }
        return (active, current, longest);
    }

    public static int CountCharacters(string text) => text.EnumerateRunes().Count(Rune.IsLetterOrDigit);
}

// One local calendar bucket per day. No transcript, audio, app name or precise timestamp.
// Snapshot readers share the same immutable daily totals until the underlying file changes.
// The desktop has a single writer process. Multiple store instances can target that file.
public sealed class DictationStatsStore(string path)
{
    private static readonly Lock FileGate = new();
    private DictationStats? _snapshot;
    private (DateTime Modified, long Length) _stamp;

    private static bool Valid(DictationDay day) =>
        day.Characters is > 0 and <= 100_000_000 &&
        day.Milliseconds is > 0 and <= 172_800_000 &&
        day.Sessions is > 0 and <= 1_000_000;

    private static (DateTime Modified, long Length) Stamp(string file)
    {
        var info = new FileInfo(file);
        return info.Exists ? (info.LastWriteTimeUtc, info.Length) : (default, -1);
    }

    private Dictionary<DateOnly, DictationDay> Read(long length)
    {
        if (length < 0) return [];
        if (length > 256 * 1024) throw new JsonException();
        var days = JsonSerializer.Deserialize<Dictionary<DateOnly, DictationDay>>(File.ReadAllBytes(path))
            ?? throw new JsonException();
        foreach (var day in days.Values)
            if (!Valid(day)) throw new JsonException();
        return days;
    }

    private static bool StorageError(Exception e) => e is IOException or UnauthorizedAccessException or JsonException;

    public DictationStats? Load(DateOnly today)
    {
        lock (FileGate)
        {
            try
            {
                var stamp = Stamp(path);
                if (_snapshot?.Today == today && _stamp == stamp) return _snapshot;
                _snapshot = new(Read(stamp.Length), today);
                _stamp = stamp;
                return _snapshot;
            }
            catch (Exception e) when (StorageError(e))
            {
                _snapshot = null;
                return null;
            }
        }
    }

    public bool Record(DateOnly date, int characters, TimeSpan duration)
    {
        if (characters <= 0 || duration <= TimeSpan.Zero) return false;
        lock (FileGate)
        {
            string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                // A fresh read under the same lock prevents lost increments and never mutates a published snapshot.
                var days = Read(Stamp(path).Length);
                var updated = days.GetValueOrDefault(date) + new DictationDay(characters, Math.Max(1, (long)duration.TotalMilliseconds), 1);
                if (!Valid(updated)) return false;
                days[date] = updated;
                foreach (var key in days.Keys.Where(k => date.DayNumber - k.DayNumber > 364).ToArray()) days.Remove(key);
                Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
                try
                {
                    File.WriteAllBytes(temp, JsonSerializer.SerializeToUtf8Bytes(days));
                    File.Move(temp, path, true);
                    _snapshot = null;
                }
                finally { if (File.Exists(temp)) File.Delete(temp); }
                return true;
            }
            catch (Exception e) when (StorageError(e)) { return false; }
        }
    }
}
