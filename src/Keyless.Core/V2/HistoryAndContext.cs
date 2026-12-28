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
    int Revision = 1,
    string? SessionKey = null);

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
    string ReasonCode,
    bool IsFarSessionReference = false,
    string[]? WindowTitleTerms = null);

/// <summary>
/// Local persistent dictation history (Section 20 &amp; 22):
/// - Default 30-day retention (or Forever / Off).
/// - Single delete + clear-all with generation &amp; tombstones so late async callbacks
///   NEVER resurrect deleted entries or leaked evidence.
/// - Atomic temp-file writes, optional DPAPI byte encryption wrapper.
/// </summary>
public sealed class HistoryStore
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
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

    public bool Delete(Guid resultId, UnifiedLexicon? lexicon = null, ContextResolver? context = null)
    {
        lock (_gate)
        {
            _tombstones.Add(resultId);
            bool removed = _entries.RemoveAll(e => e.ResultId == resultId) > 0;
            if (removed) SaveLocked();
            lexicon?.RemoveUnconfirmedEvidence(resultId);
            context?.InvalidateResult(resultId);
            return removed;
        }
    }

    public void ClearAll(UnifiedLexicon? lexicon = null, bool alsoForgetAutoTerms = false, ContextResolver? context = null)
    {
        lock (_gate)
        {
            _clearGeneration++;
            foreach (var e in _entries) _tombstones.Add(e.ResultId);
            _entries.Clear();
            SaveLocked();
        }
        context?.Reset();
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

    internal HistoryEntry[] AllReliableForApp(string appName, DateTimeOffset nowUtc)
    {
        if (Retention == HistoryRetention.Off) return [];
        lock (_gate)
        {
            PruneExpiredLocked(nowUtc);
            return _entries
                .Where(e => e.AppName.Equals(appName, StringComparison.OrdinalIgnoreCase) &&
                            e.Disposition is DeliveryDisposition.Confirmed or DeliveryDisposition.AppApplied &&
                            !e.HasDisputedEdit)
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
/// v2.2 Multi-Session 32-Slot LRU Context Pool + Cold History Backfill (Improvement 1):
/// - Switching across apps (Codex &lt;-&gt; WeChat), multiple windows, or Keyless itself NEVER wipes other active slots!
/// - Only sessions where the user completed >= 1 dictation enter the hot pool (max 32 slots, &lt; 30 KB).
/// - Tier 1 (Workspace/Project terms): long-lived across sessions.
/// - Tier 2 (Strong-anchor session body): up to 12 hours (handles 2-3h Codex runs!) with cold backfill from HistoryStore;
///   items older than 30 minutes are flagged IsFarSessionReference = true (terminology/reference only).
/// - Tier 3 (Weak-anchor multi-session hubs like WeChat main panel): strict 3-minute window, degrades to TermsOnly.
/// </summary>
public sealed class ContextResolver
{
    public const int MaxActiveSlots = 32;
    public const int MaxBodyRecords = 2;
    public const int MaxBodyUnits = 250;
    public static readonly TimeSpan MaxContextAge = TimeSpan.FromMinutes(3);
    public static readonly TimeSpan MaxWeakBodyAge = TimeSpan.FromMinutes(3);
    public static readonly TimeSpan NearBodyAge = TimeSpan.FromMinutes(30);
    public static readonly TimeSpan MaxStrongBodyAge = TimeSpan.FromHours(12);

    private sealed class SessionSlot
    {
        public required string SlotKey { get; init; }
        public required string AppName { get; init; }
        public nint WindowHandle { get; set; }
        public string WindowTitle { get; set; } = "";
        public AnchorStrength Strength { get; set; }
        public DateTimeOffset LastDictatedUtc { get; set; }
        public List<HistoryEntry> RecentEntries { get; } = [];
    }

    private readonly Lock _gate = new();
    private readonly Dictionary<string, SessionSlot> _slots = new(StringComparer.OrdinalIgnoreCase);

    // Legacy single-slot tracking preserved strictly for backward-compatible Resolve(SessionIdentity) overload
    private nint _lastWindowHandle;
    private string _lastWindowTitle = "";
    private string? _lastConversationId;

    public int ActiveSlotCount { get { lock (_gate) return _slots.Count; } }

    /// <summary>
    /// Records a completed dictation into its dedicated LRU session slot.
    /// Background apps without dictation never consume slots.
    /// </summary>
    public void RecordCompletedTurn(
        WindowContextInfo ctx,
        HistoryEntry entry,
        DateTimeOffset nowUtc,
        Func<nint, bool>? isWindowAlive = null)
    {
        if (entry.Disposition is not (DeliveryDisposition.Confirmed or DeliveryDisposition.AppApplied)) return;
        if (entry.HasDisputedEdit) return;

        string key = BuildSlotKey(ctx);
        lock (_gate)
        {
            if (!_slots.TryGetValue(key, out var slot))
            {
                slot = new SessionSlot
                {
                    SlotKey = key,
                    AppName = ctx.AppName,
                    WindowHandle = ctx.WindowHandle,
                    WindowTitle = ctx.WindowTitle,
                    Strength = ctx.AnchorStrength,
                    LastDictatedUtc = nowUtc
                };
                _slots[key] = slot;
            }
            else
            {
                slot.WindowHandle = ctx.WindowHandle;
                slot.WindowTitle = ctx.WindowTitle;
                slot.Strength = ctx.AnchorStrength;
                slot.LastDictatedUtc = nowUtc;
            }

            slot.RecentEntries.RemoveAll(e => e.ResultId == entry.ResultId);
            slot.RecentEntries.Insert(0, entry);
            if (slot.RecentEntries.Count > MaxBodyRecords)
                slot.RecentEntries.RemoveRange(MaxBodyRecords, slot.RecentEntries.Count - MaxBodyRecords);

            EvictIfNeededLocked(isWindowAlive);
        }
    }

    /// <summary>
    /// Immediately scrubs a deleted history entry from all cached LRU slots.
    /// </summary>
    public void InvalidateResult(Guid resultId)
    {
        lock (_gate)
        {
            foreach (var slot in _slots.Values)
                slot.RecentEntries.RemoveAll(e => e.ResultId == resultId);
        }
    }

    /// <summary>
    /// v2.2 primary entry point using WindowContextInfo (multi-session LRU + cold backfill + L1 window terms + S/A/C boosts).
    /// </summary>
    public ResolvedContext ResolveForWindow(
        ContextLevel level,
        WindowContextInfo ctx,
        UnifiedLexicon lexicon,
        HistoryStore history,
        int termCapacity,
        DateTimeOffset nowUtc,
        StyleAndHistoryMiner? miner = null)
    {
        string[] titleTerms = ctx.TitleTerms ?? [];

        if (level == ContextLevel.Off)
        {
            var baseTerms = lexicon.SelectForCloud(ctx.AppName, ctx.ProjectName, termCapacity, nowUtc);
            return new(baseTerms.StandardTerms, [], false, "CONTEXT_OFF", false, titleTerms);
        }

        // Tier 1: Long-lived workspace/app term boost from verified dictionary + A-tier history consensus
        var boostWords = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var activeSnap = lexicon.Snapshot();
        var appReliable = history.AllReliableForApp(ctx.AppName, nowUtc);
        foreach (var entry in appReliable.Take(40))
        {
            string body = entry.ObservedUpdate ?? entry.FinalText;
            foreach (var term in activeSnap.Terms)
            {
                if (term.Status == EntryStatus.Active && !term.LocalOnly &&
                    body.Contains(term.Written, StringComparison.OrdinalIgnoreCase))
                    boostWords.Add(term.Written);
            }
        }

        var budgeted = lexicon.SelectForCloud(ctx.AppName, ctx.ProjectName, termCapacity, nowUtc, boostWords);

        // Merge A-tier mined consensus terms + L1 window title terms (all capped within termCapacity)
        var mergedTerms = new List<string>(budgeted.StandardTerms);
        var seen = new HashSet<string>(mergedTerms, StringComparer.OrdinalIgnoreCase);
        if (miner != null)
        {
            foreach (var mined in miner.MineAppConsensusTerms(history, ctx.AppName, nowUtc, maxTerms: 15))
            {
                if (mergedTerms.Count >= termCapacity) break;
                if (seen.Add(mined.Term)) mergedTerms.Add(mined.Term);
            }
        }
        foreach (var t in titleTerms)
        {
            if (mergedTerms.Count >= termCapacity) break;
            if (seen.Add(t)) mergedTerms.Add(t);
        }

        if (level == ContextLevel.TermsOnly)
            return new(mergedTerms.ToArray(), [], false, "CONTEXT_TERMS_ONLY", false, titleTerms);

        // Tier 2 (Strong anchor <= 12h + cold backfill) vs Tier 3 (Weak anchor <= 3m)
        TimeSpan bodyWindow = ctx.AnchorStrength == AnchorStrength.Strong ? MaxStrongBodyAge : MaxWeakBodyAge;
        string slotKey = BuildSlotKey(ctx);
        List<HistoryEntry> candidates = [];

        lock (_gate)
        {
            if (_slots.TryGetValue(slotKey, out var slot))
            {
                candidates.AddRange(slot.RecentEntries.Where(e => nowUtc - e.CreatedUtc <= bodyWindow));
            }
        }

        // Cold backfill from encrypted HistoryStore for strong anchors (e.g., Codex ran 2-3h or app restarted)
        if (candidates.Count < MaxBodyRecords && ctx.AnchorStrength == AnchorStrength.Strong)
        {
            var cutoff = nowUtc - bodyWindow;
            var backfilled = appReliable
                .Where(e => e.CreatedUtc >= cutoff &&
                            (string.Equals(e.SessionKey, ctx.SessionKey, StringComparison.OrdinalIgnoreCase) ||
                             string.Equals(e.WindowTitle, ctx.WindowTitle, StringComparison.Ordinal)))
                .Where(e => candidates.All(c => c.ResultId != e.ResultId))
                .Take(MaxBodyRecords - candidates.Count);
            candidates.AddRange(backfilled);
        }
        else if (candidates.Count == 0 && ctx.AnchorStrength == AnchorStrength.Weak)
        {
            // Weak multi-session hubs ONLY reuse body if same title within strict 3 minutes
            var cutoff = nowUtc - MaxWeakBodyAge;
            var recentWeak = appReliable
                .Where(e => e.CreatedUtc >= cutoff &&
                            string.Equals(e.SessionKey, ctx.SessionKey, StringComparison.OrdinalIgnoreCase) &&
                            string.Equals(e.WindowTitle, ctx.WindowTitle, StringComparison.Ordinal))
                .Take(MaxBodyRecords);
            candidates.AddRange(recentWeak);
        }

        if (candidates.Count == 0)
            return new(mergedTerms.ToArray(), [], false, "CONTEXT_TERMS_ONLY", false, titleTerms);

        var picked = new List<string>(MaxBodyRecords);
        int usedUnits = 0;
        DateTimeOffset newest = DateTimeOffset.MinValue;
        foreach (var item in candidates.OrderByDescending(c => c.CreatedUtc).Take(MaxBodyRecords))
        {
            string text = (item.ObservedUpdate ?? item.FinalText).Trim();
            int units = SpokenDirectiveParser.VisibleUnits(text);
            if (units == 0 || usedUnits + units > MaxBodyUnits) continue;
            picked.Add(text);
            usedUnits += units;
            if (item.CreatedUtc > newest) newest = item.CreatedUtc;
        }
        picked.Reverse(); // Chronological order (oldest -> newest)

        bool isFar = picked.Count > 0 && (nowUtc - newest) > NearBodyAge;
        string code = picked.Count == 0
            ? "CONTEXT_TERMS_ONLY"
            : isFar ? "CONTEXT_FAR_SESSION_REF" : "CONTEXT_SESSION_BODY";

        return new(mergedTerms.ToArray(), picked.ToArray(), picked.Count > 0, code, isFar, titleTerms);
    }

    /// <summary>
    /// Backward-compatible v2.1 entry point enforcing strict 6-check same-conversation boundary.
    /// </summary>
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
            var baseTerms = lexicon.SelectForCloud(current.AppName, projectName, termCapacity, nowUtc);
            return new(baseTerms.StandardTerms, [], false, "CONTEXT_OFF");
        }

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
        picked.Reverse();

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
            _slots.Clear();
            _lastWindowHandle = 0;
            _lastWindowTitle = "";
            _lastConversationId = null;
        }
    }

    private static string BuildSlotKey(WindowContextInfo ctx) =>
        $"{ctx.AppName.ToLowerInvariant()}|{ctx.SessionKey}";

    private void EvictIfNeededLocked(Func<nint, bool>? isWindowAlive)
    {
        while (_slots.Count > MaxActiveSlots)
        {
            SessionSlot? victim = null;
            if (isWindowAlive != null)
            {
                victim = _slots.Values
                    .Where(s => s.WindowHandle != 0 && !isWindowAlive(s.WindowHandle))
                    .OrderBy(s => s.LastDictatedUtc)
                    .FirstOrDefault();
            }
            victim ??= _slots.Values.OrderBy(s => s.LastDictatedUtc).First();
            _slots.Remove(victim.SlotKey);
        }
    }
}
