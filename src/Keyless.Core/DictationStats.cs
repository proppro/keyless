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
public sealed class DictationStatsStore(string path)
{
    private Dictionary<DateOnly, DictationDay> Read()
    {
        if (!File.Exists(path)) return [];
        if (new FileInfo(path).Length > 256 * 1024) throw new JsonException();
        var days = JsonSerializer.Deserialize<Dictionary<DateOnly, DictationDay>>(File.ReadAllBytes(path))
            ?? throw new JsonException();
        if (days.Values.Any(day => day.Characters is <= 0 or > 100_000_000 ||
                day.Milliseconds is <= 0 or > 172_800_000 || day.Sessions is <= 0 or > 1_000_000))
            throw new JsonException();
        return days;
    }

    private static bool StorageError(Exception e) => e is IOException or UnauthorizedAccessException or JsonException;

    public DictationStats? Load(DateOnly today)
    {
        try { return new(Read(), today); }
        catch (Exception e) when (StorageError(e)) { return null; }
    }

    public bool Record(DateOnly date, int characters, TimeSpan duration)
    {
        if (characters <= 0 || duration <= TimeSpan.Zero) return false;
        string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            var days = Read();
            days[date] = days.GetValueOrDefault(date) + new DictationDay(characters, Math.Max(1, (long)duration.TotalMilliseconds), 1);
            foreach (var key in days.Keys.Where(k => k < date.AddDays(-364)).ToArray()) days.Remove(key);
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
            try
            {
                File.WriteAllBytes(temp, JsonSerializer.SerializeToUtf8Bytes(days));
                File.Move(temp, path, true);
            }
            finally { if (File.Exists(temp)) File.Delete(temp); }
            return true;
        }
        catch (Exception e) when (StorageError(e)) { return false; }
    }
}
