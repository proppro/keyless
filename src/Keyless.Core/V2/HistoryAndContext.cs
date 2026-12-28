using System.Text.Encodings.Web;
using System.Text.Json;

namespace Keyless.Core.V2;

public enum HistoryRetention { Days30, Forever, Off }
public enum ContextLevel { TermsAndSessionBody, TermsOnly, Off }

public sealed record HistoryEntry(
    Guid ResultId,
    Guid SessionId,
    DateTimeOffset CreatedUtc,
    string AppName,
    string WindowTitle,
    string? ConversationId,
    string RawText,
    string FinalText,
    string? ObservedUpdate,
    TextChoice Choice,
    DeliveryDisposition Disposition,
    bool HasDisputedEdit = false,
    int Revision = 1);

public sealed record HistoryPage(HistoryEntry[] Items, bool HasMore, int TotalCount);

public sealed record SessionIdentity(
    string AppName,
    nint WindowHandle,
    string WindowTitle,
    string? StableConversationId);

public sealed record ResolvedContext(
    string[] StandardTerms,
    string[] BodySnippets,
    bool UsedSessionBody,
    string ReasonCode);

/// <summary>
/// Local persistent dictation history (Section 20 & 22):
/// - Default 30-day retention (or Forever / Off).
/// - Single delete + clear-all with generation & tombstones so late async callbacks
///   NEVER resurrect deleted entries or leaked evidence.
/// - Atomic temp-file writes, optional DPAPI byte encryption wrapper.
/// </summary>
public sealed class HistoryStore
{
    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = false,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private sealed record PersistedData(int ClearGeneration, HistoryEntry[] Entries);

    private readonly Lock _gate = new();
    private readonly string? _path;
    private readonly Func<byte[], byte[]>? _protect;
    private readonly Func<byte[], byte[]>? _unprotect;
    private readonly List<HistoryEntry> _entries = [];
    private readonly HashSet<Guid> _tombstones = [];
    private int _clearGeneration;

    public HistoryRetention Retention { get; set; } = HistoryRetention.Days30;
    public int ClearGeneration { get { lock (_gate) return _clearGeneration; } }

    public HistoryStore(string? path = null, Func<byte[], byte[]>? protect = null, Func<byte[], byte[]>? unprotect = null)
    {
        _path = path;
        _protect = protect;
        _unprotect = unprotect;
        if (path != null) Load();
    }

    public bool Record(HistoryEntry entry, DateTimeOffset nowUtc)
    {
        if (Retention == HistoryRetention.Off) return false;
        if (string.IsNullOrWhiteSpace(entry.FinalText)) return false;
        lock (_gate)
        {
            if (_tombstones.Contains(entry.ResultId)) return false;
            PruneExpiredLocked(nowUtc);
            int existing = _entries.FindIndex(e => e.ResultId == entry.ResultId);
            if (existing >= 0) _entries[existing] = entry;
            else _entries.Add(entry);
            SaveLocked();
            return true;
        }
    }

    /// <summary>
    /// Updates an existing record with observed external revision U.
    /// Rejects late callbacks if the record was deleted or history was cleared!
    /// </summary>
    public bool TryAttachObservedUpdate(Guid resultId, int expectedGeneration, string observedUpdate, bool hasDisputedEdit)
    {
        lock (_gate)
        {
            if (_clearGeneration != expectedGeneration || _tombstones.Contains(resultId))
                return false;
            int idx = _entries.FindIndex(e => e.ResultId == resultId);
            if (idx < 0) return false;
            var cur = _entries[idx];
            _entries[idx] = cur with
            {
                ObservedUpdate = observedUpdate,
                HasDisputedEdit = hasDisputedEdit,
                Revision = cur.Revision + 1
            };
            SaveLocked();
            return true;
        }
    }

    public HistoryPage Search(string? query, int skip, int take, DateTimeOffset nowUtc)
    {
        lock (_gate)
        {
            PruneExpiredLocked(nowUtc);
            IEnumerable<HistoryEntry> seq = _entries.OrderByDescending(e => e.CreatedUtc).ThenByDescending(e => e.ResultId);
            if (!string.IsNullOrWhiteSpace(query))
            {
                string q = query.Trim();
                seq = seq.Where(e =>
                    e.FinalText.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                    e.RawText.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                    (e.ObservedUpdate != null && e.ObservedUpdate.Contains(q, StringComparison.OrdinalIgnoreCase)) ||
                    e.AppName.Contains(q, StringComparison.OrdinalIgnoreCase));
            }
            var all = seq.ToArray();
            var page = all.Skip(Math.Max(0, skip)).Take(Math.Clamp(take, 1, 100)).ToArray();
            return new(page, skip + page.Length < all.Length, all.Length);
        }
    }

    public HistoryEntry? Get(Guid resultId, DateTimeOffset nowUtc)
    {
        lock (_gate)
        {
            PruneExpiredLocked(nowUtc);
            return _entries.FirstOrDefault(e => e.ResultId == resultId);
        }
    }

    public bool Delete(Guid resultId, UnifiedLexicon? lexicon = null)
    {
        lock (_gate)
        {
            _tombstones.Add(resultId);
            bool removed = _entries.RemoveAll(e => e.ResultId == resultId) > 0;
            if (removed) SaveLocked();
            lexicon?.RemoveUnconfirmedEvidence(resultId);
            return removed;
        }
    }

    public void ClearAll(UnifiedLexicon? lexicon = null, bool alsoForgetAutoTerms = false)
    {
        lock (_gate)
        {
            _clearGeneration++;
            foreach (var e in _entries) _tombstones.Add(e.ResultId);
            _entries.Clear();
            SaveLocked();
        }
        if (alsoForgetAutoTerms) lexicon?.ClearAutoLearned();
    }

    internal HistoryEntry[] RecentForContext(DateTimeOffset nowUtc, TimeSpan maxAge)
    {
        if (Retention == HistoryRetention.Off) return [];
        lock (_gate)
        {
            PruneExpiredLocked(nowUtc);
            var cutoff = nowUtc - maxAge;
            return _entries
                .Where(e => e.CreatedUtc >= cutoff)
                .OrderByDescending(e => e.CreatedUtc)
                .ToArray();
        }
    }

    private void PruneExpiredLocked(DateTimeOffset nowUtc)
    {
        if (Retention != HistoryRetention.Days30) return;
        var cutoff = nowUtc - TimeSpan.FromDays(30);
        if (_entries.RemoveAll(e => e.CreatedUtc < cutoff) > 0)
            SaveLocked();
    }

    private void Load()
    {
        if (string.IsNullOrEmpty(_path) || !File.Exists(_path)) return;
        try
        {
            byte[] bytes = File.ReadAllBytes(_path);
            if (_unprotect != null) bytes = _unprotect(bytes);
            var data = JsonSerializer.Deserialize<PersistedData>(bytes, Json);
            if (data == null) return;
            _clearGeneration = data.ClearGeneration;
            _entries.Clear();
            _entries.AddRange(data.Entries ?? []);
        }
        catch { /* Keep unreadable file untouched. */ }
    }

    private void SaveLocked()
    {
        if (string.IsNullOrEmpty(_path)) return;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(_path))!);
            byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(new PersistedData(_clearGeneration, _entries.ToArray()), Json);
            if (_protect != null) bytes = _protect(bytes);
            string tmp = _path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            File.WriteAllBytes(tmp, bytes);
            File.Move(tmp, _path, true);
        }
        catch { /* Storage failure never blocks dictation. */ }
    }
}

/// <summary>
/// Section 21: Strict 6-check session-aware context resolver.
/// - Default: Terms + verified same-session recent body (<= 2 items, <= 3 min, <= 250 units).
/// - Window title change immediately clears; same title without stable conversation/draft ID degrades cleanly to TermsOnly.
/// - Disputed edits or unconfirmed candidates NEVER bypass UnifiedLexicon eligibility via history.
/// </summary>
public sealed class ContextResolver
{
    public const int MaxBodyRecords = 2;
    public const int MaxBodyUnits = 250;
    public static readonly TimeSpan MaxContextAge = TimeSpan.FromMinutes(3);

    private readonly Lock _gate = new();
    private nint _lastWindowHandle;
    private string _lastWindowTitle = "";
    private string? _lastConversationId;

    public ResolvedContext Resolve(
        ContextLevel level,
        SessionIdentity current,
        string? projectName,
        UnifiedLexicon lexicon,
        HistoryStore history,
        int termCapacity,
        DateTimeOffset nowUtc)
    {
        bool titleChanged;
        bool conversationVerified;
        lock (_gate)
        {
            titleChanged = _lastWindowHandle != 0 &&
                (_lastWindowHandle != current.WindowHandle ||
                 !string.Equals(_lastWindowTitle, current.WindowTitle, StringComparison.Ordinal));
            conversationVerified = !titleChanged &&
                !string.IsNullOrWhiteSpace(current.StableConversationId) &&
                string.Equals(_lastConversationId, current.StableConversationId, StringComparison.Ordinal);

            _lastWindowHandle = current.WindowHandle;
            _lastWindowTitle = current.WindowTitle;
            _lastConversationId = current.StableConversationId;
        }

        if (level == ContextLevel.Off)
        {
            // Closing recent context NEVER disables the independent D22 dictionary!
            var baseTerms = lexicon.SelectForCloud(current.AppName, projectName, termCapacity, nowUtc);
            return new(baseTerms.StandardTerms, [], false, "CONTEXT_OFF");
        }

        // Gather recent reliable entries within 3 min to boost ONLY already-eligible dictionary terms
        var recent = history.RecentForContext(nowUtc, MaxContextAge)
            .Where(e => e.AppName.Equals(current.AppName, StringComparison.OrdinalIgnoreCase) &&
                        e.Disposition is DeliveryDisposition.Confirmed or DeliveryDisposition.AppApplied &&
                        !e.HasDisputedEdit)
            .ToArray();

        var boostWords = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var activeSnap = lexicon.Snapshot();
        foreach (var entry in recent)
        {
            string body = entry.ObservedUpdate ?? entry.FinalText;
            foreach (var term in activeSnap.Terms)
            {
                if (term.Status == EntryStatus.Active && !term.LocalOnly &&
                    body.Contains(term.Written, StringComparison.OrdinalIgnoreCase))
                    boostWords.Add(term.Written);
            }
        }

        var budgeted = lexicon.SelectForCloud(current.AppName, projectName, termCapacity, nowUtc, boostWords);

        if (level == ContextLevel.TermsOnly || titleChanged || !conversationVerified)
            return new(budgeted.StandardTerms, [], false, "CONTEXT_TERMS_ONLY");

        // All 6 checks for body snippets:
        // 1) Same app/window/title  2) Stable conversation ID matches  3) Confirmed/AppApplied only
        // 4) No disputed edits      5) <= 2 items, <= 3 min, <= 250 visible units
        var qualified = recent
            .Where(e => string.Equals(e.WindowTitle, current.WindowTitle, StringComparison.Ordinal) &&
                        string.Equals(e.ConversationId, current.StableConversationId, StringComparison.Ordinal))
            .Take(MaxBodyRecords)
            .ToList();

        var picked = new List<string>(MaxBodyRecords);
        int usedUnits = 0;
        foreach (var item in qualified)
        {
            string text = (item.ObservedUpdate ?? item.FinalText).Trim();
            int units = SpokenDirectiveParser.VisibleUnits(text);
            if (units == 0 || usedUnits + units > MaxBodyUnits) continue;
            picked.Add(text);
            usedUnits += units;
        }
        picked.Reverse(); // Chronological order (oldest -> newest)

        return new(
            budgeted.StandardTerms,
            picked.ToArray(),
            picked.Count > 0,
            picked.Count > 0 ? "CONTEXT_SESSION_BODY" : "CONTEXT_TERMS_ONLY");
    }

    public void Reset()
    {
        lock (_gate)
        {
            _lastWindowHandle = 0;
            _lastWindowTitle = "";
            _lastConversationId = null;
        }
    }
}
