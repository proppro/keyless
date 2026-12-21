using System.Text.RegularExpressions;

namespace Keyless.Core;

// Short-lived anchors are never serialized. Document edges are valid boundaries
// only when the provider confirms the edge is actually in the captured range.
public sealed record DictationAnchor(string Left, string Right, string Original)
{
    public static DictationAnchor? Capture(string before, string after, string inserted, bool start, bool end)
    {
        if (!DictationChange.Eligible(inserted) || !before.EndsWith(inserted, StringComparison.Ordinal)) return null;
        var prefix = before[..^inserted.Length];
        if (!start && prefix.Length < 8 || !end && after.Length < 8) return null;
        return new(prefix.Length > 12 ? prefix[^12..] : prefix, after.Length > 12 ? after[..12] : after, inserted);
    }

    public string? Locate(string sample, bool start, bool end)
    {
        int Unique(string edge)
        {
            int i = sample.IndexOf(edge, StringComparison.Ordinal);
            return i == sample.LastIndexOf(edge, StringComparison.Ordinal) ? i : -1;
        }
        int left = Left.Length == 0 ? start ? 0 : -1 : Unique(Left);
        int right = Right.Length == 0 ? end ? sample.Length : -1 : Unique(Right);
        if (left < 0 || right <= left + Left.Length || right - left - Left.Length > Original.Length + 24) return null;
        return sample[(left + Left.Length)..right];
    }
}

public static partial class DictationChange
{
    [GeneratedRegex(@"(?i)https?://|www\.|[@\\/:=]|(?:\d[ -]?){6,}|[a-z0-9_-]{25,}|secret|token\s+[\w-]{8,}|api[ _-]?key|口令|账号|账户|密碼")]
    private static partial Regex Private();
    [GeneratedRegex(@"^[a-zA-Z]{2,24}$")]
    private static partial Regex Name();
    [GeneratedRegex(@"^(?:[a-zA-Z]{1,16}(?: [a-zA-Z]{1,16}){0,2}|[一-鿿]{2,8})$")]
    private static partial Regex Alias();

    public static bool Eligible(string s) => s.Length is >= 2 and <= 320 && !s.Any(char.IsControl) &&
        !PersonalAI.Sensitive(s) && !Private().IsMatch(s);

    // Keep only one lexical substitution. Expand through shared Latin letters
    // so "Keyles" -> "Keyless" is a word correction, not an insertion of 's'.
    public static WordRule? Extract(string before, string after)
    {
        if (before == after || !Eligible(before) || !Eligible(after)) return null;
        int a = 0, b = before.Length, c = after.Length;
        while (a < b && a < c && before[a] == after[a]) a++;
        while (b > a && c > a && before[b - 1] == after[c - 1]) { b--; c--; }
        while (a > 0 && char.IsAsciiLetterOrDigit(before[a - 1])) a--;
        while (b < before.Length && char.IsAsciiLetterOrDigit(before[b])) { b++; c++; }
        var from = before[a..b];
        var to = after[a..c];
        if (from.Length is < 2 or > 24 || !Alias().IsMatch(from) || !Name().IsMatch(to))
            return null;
        bool han = from[0] >= '一';
        var plain = from.Replace(" ", "");
        if (han)
        {
            if (!to.Any(char.IsAsciiLetterUpper)) return null;
        }
        else if (!plain.Equals(to, StringComparison.OrdinalIgnoreCase))
        {
            // Avoid interpreting unrelated rewrites or a change of intent as spelling.
            if (plain.Length < 3 || !(Similar(plain.ToLowerInvariant(), to.ToLowerInvariant()) ||
                NameSounds.Similar(plain, to) && to.Any(char.IsAsciiLetterUpper))) return null;
        }
        return new(from, to);
    }

    private static bool Similar(string a, string b)
    {
        if (b.StartsWith(a, StringComparison.Ordinal) && b.Length <= a.Length + 4) return true;
        Span<int> row = stackalloc int[b.Length + 1];
        for (int j = 0; j < row.Length; j++) row[j] = j;
        for (int i = 1; i <= a.Length; i++)
        {
            int last = row[0]++;
            for (int j = 1; j <= b.Length; j++)
            {
                int above = row[j];
                row[j] = Math.Min(Math.Min(above, row[j - 1]) + 1, last + (a[i - 1] == b[j - 1] ? 0 : 1));
                last = above;
            }
        }
        return row[^1] <= (a.Length >= 6 ? 2 : 1);
    }
}
