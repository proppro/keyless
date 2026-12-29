using System.Text.Encodings.Web;
using System.Text.Json;

namespace Keyless.Core.V2;

public enum TermSource { Manual, Auto, Remembered }
public enum TermScope { Global, App, Project }
public enum EntryStatus { Active, Candidate, Paused, Disabled }

public sealed record LexiconTerm(
    Guid TermId,
    string Written,
    string NormalizedKey,
    TermSource Source,
    TermScope Scope,
    string ScopeKey,
    EntryStatus Status,
    bool LocalOnly,
    bool Pinned,
    int UseCount,
    DateTimeOffset CreatedUtc,
    DateTimeOffset LastConfirmedUtc,
    Guid[] EvidenceResultIds);

public sealed record LexiconRelation(
    Guid RelationId,
    string Heard,
    Guid TermId,
    string Written,
    TermScope Scope,
    string ScopeKey,
    EntryStatus Status,
    bool AlwaysReplace,
    TermSource Source,
    Guid[] EvidenceResultIds,
    DateTimeOffset LastConfirmedUtc);

public sealed record LexiconSnapshot(
    int Version,
    LexiconTerm[] Terms,
    LexiconRelation[] Relations,
    string[]? DeletedKeys = null,
    bool LegacyWordsMigrated = false)
{
    public static readonly LexiconSnapshot Empty = new(1, [], []);
}

public sealed record CloudTermBudget(
    string[] StandardTerms,
    int TotalEligible,
    int AttachedCount,
    int TruncatedCount);

public sealed record RememberReceipt(
    Guid TermId,
    Guid? RelationId,
    string Written,
    string? Heard,
    bool CreatedTerm,
    bool CreatedRelation);

public sealed record ObservationDiff(string OldSpan, string NewSpan, int OldStart, int OldLength);

/// <summary>
/// Unified v2.1 dictionary & auto-learning store (D19-D22, D29):
/// - Single source of truth for standard terms, relations, and always-replace rules.
/// - Zero-popup auto-learning: high-confidence English tech mishearings activate globally on 1st edit;
///   Chinese homophones require 2 independent ResultIds and stay in narrow scope.
/// - R/S/B/F/U attribution: LLM regressions pause bad relations without polluting ASR.
/// - Single-hit negative feedback immediately pauses only the offending relation (keeps standard term intact).
/// - D29 hotword budgeter: Pinned > 24h newly learned/remembered > Current scope > Recent high-freq.
/// </summary>
public sealed class UnifiedLexicon
{
    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private readonly Lock _gate = new();
    private readonly string? _path;
    private readonly Func<byte[], byte[]>? _protect;
    private readonly Func<byte[], byte[]>? _unprotect;
    private readonly List<LexiconTerm> _terms = [];
    private readonly List<LexiconRelation> _relations = [];
    private readonly HashSet<string> _deletedKeys = new(StringComparer.Ordinal);
    private bool _legacyWordsMigrated;
    private int _version = 1;

    public UnifiedLexicon(string? path = null, Func<byte[], byte[]>? protect = null, Func<byte[], byte[]>? unprotect = null)
    {
        _path = path;
        _protect = protect;
        _unprotect = unprotect;
        if (path != null) Load();
    }

    public LexiconSnapshot Snapshot()
    {
        lock (_gate) return new(_version, _terms.ToArray(), _relations.ToArray(), _deletedKeys.ToArray(), _legacyWordsMigrated);
    }

    public static string NormalizeKey(string written)
    {
        // Preserve meaningful programming symbols: C, C++, C#, .NET stay distinct!
        return written.Trim().ToLowerInvariant();
    }

    public LexiconTerm AddManual(string written, TermScope scope = TermScope.Global, string scopeKey = "",
        bool localOnly = false, bool pinned = false, DateTimeOffset? nowUtc = null)
    {
        string clean = written.Trim();
        if (clean.Length is < 1 or > 64) throw new ArgumentException("词条长度须在 1 至 64 个字符之间。");
        var now = nowUtc ?? DateTimeOffset.UtcNow;
        string key = NormalizeKey(clean);
        lock (_gate)
        {
            _deletedKeys.Remove(key);
            var existing = _terms.FirstOrDefault(t => t.NormalizedKey == key && t.Scope == scope &&
                t.ScopeKey.Equals(scopeKey, StringComparison.OrdinalIgnoreCase));
            if (existing != null)
            {
                var updated = existing with
                {
                    Written = clean,
                    Source = TermSource.Manual,
                    Status = EntryStatus.Active,
                    LocalOnly = localOnly,
                    Pinned = pinned || existing.Pinned,
                    LastConfirmedUtc = now
                };
                ReplaceTermLocked(existing.TermId, updated);
                SaveLocked();
                return updated;
            }
            var created = new LexiconTerm(Guid.NewGuid(), clean, key, TermSource.Manual, scope, scopeKey,
                EntryStatus.Active, localOnly, pinned, 1, now, now, []);
            _terms.Add(created);
            SaveLocked();
            return created;
        }
    }

    public LexiconRelation AddManualRelation(string heard, string written, bool alwaysReplace = false,
        TermScope scope = TermScope.Global, string scopeKey = "", bool localOnly = false, DateTimeOffset? nowUtc = null)
    {
        var now = nowUtc ?? DateTimeOffset.UtcNow;
        var term = AddManual(written, scope, scopeKey, localOnly, false, now);
        string cleanHeard = heard.Trim();
        lock (_gate)
        {
            var existing = _relations.FirstOrDefault(r =>
                r.Heard.Equals(cleanHeard, StringComparison.OrdinalIgnoreCase) &&
                r.Scope == scope && r.ScopeKey.Equals(scopeKey, StringComparison.OrdinalIgnoreCase));
            if (existing != null)
            {
                var updated = existing with
                {
                    TermId = term.TermId,
                    Written = term.Written,
                    Status = EntryStatus.Active,
                    AlwaysReplace = alwaysReplace,
                    Source = TermSource.Manual,
                    LastConfirmedUtc = now
                };
                ReplaceRelationLocked(existing.RelationId, updated);
                SaveLocked();
                return updated;
            }
            var rel = new LexiconRelation(Guid.NewGuid(), cleanHeard, term.TermId, term.Written, scope, scopeKey,
                EntryStatus.Active, alwaysReplace, TermSource.Manual, [], now);
            _relations.Add(rel);
            SaveLocked();
            return rel;
        }
    }

    /// <summary>
    /// Saves a term/optional relation via QuickRememberMenu with exact CreatedTerm/CreatedRelation tracking
    /// so immediate Undo always works cleanly without deleting pre-existing manual words.
    /// </summary>
    public RememberReceipt? RememberInScope(
        string selectedWord,
        string? alignedOld,
        TermScope scope,
        string scopeKey,
        bool alwaysReplace,
        DateTimeOffset nowUtc)
    {
        string clean = selectedWord.Trim();
        if (clean.Length is < 1 or > 64 || clean.Contains('\n') || PersonalAI.Sensitive(clean))
            return null;
        string key = NormalizeKey(clean);
        lock (_gate)
        {
            _deletedKeys.Remove(key);
            var existingTerm = _terms.FirstOrDefault(t => t.NormalizedKey == key && t.Scope == scope &&
                t.ScopeKey.Equals(scopeKey, StringComparison.OrdinalIgnoreCase));
            bool createdTerm = existingTerm == null;
            var term = UpsertTermLocked(clean, TermSource.Remembered, scope, scopeKey, EntryStatus.Active, null, nowUtc);

            Guid? relId = null;
            bool createdRel = false;
            if (!string.IsNullOrWhiteSpace(alignedOld) && !alignedOld.Equals(clean, StringComparison.OrdinalIgnoreCase))
            {
                string cleanHeard = alignedOld.Trim();
                var existingRel = _relations.FirstOrDefault(r =>
                    r.Heard.Equals(cleanHeard, StringComparison.OrdinalIgnoreCase) &&
                    r.Scope == scope && r.ScopeKey.Equals(scopeKey, StringComparison.OrdinalIgnoreCase));
                createdRel = existingRel == null;
                var rel = UpsertRelationLocked(cleanHeard, term, scope, scopeKey, EntryStatus.Active, TermSource.Remembered, null, nowUtc);
                if (alwaysReplace && !rel.AlwaysReplace)
                {
                    rel = rel with { AlwaysReplace = true };
                    ReplaceRelationLocked(rel.RelationId, rel);
                }
                relId = rel.RelationId;
            }
            SaveLocked();
            return new(term.TermId, relId, term.Written, alignedOld, createdTerm, createdRel);
        }
    }

    /// <summary>One-time idempotent migration of legacy Preferences.Words so restarts never overwrite user edits.</summary>
    public int MigrateLegacyWordsOnce(WordRule[] words, string[] sharedNames, DateTimeOffset nowUtc)
    {
        lock (_gate)
        {
            if (_legacyWordsMigrated) return 0;
            _legacyWordsMigrated = true;
            if (words.Length == 0)
            {
                if (_terms.Count > 0 || _relations.Count > 0) SaveLocked();
                return 0;
            }
            var shared = new HashSet<string>(sharedNames, StringComparer.OrdinalIgnoreCase);
            int migrated = 0;
            foreach (var rule in words)
            {
                string written = rule.Written?.Trim() ?? "";
                string heard = rule.Heard?.Trim() ?? "";
                if (written.Length is < 1 or > 64) continue;
                string key = NormalizeKey(written);
                if (_deletedKeys.Contains(key)) continue;
                bool localOnly = !shared.Contains(written);
                var existing = _terms.FirstOrDefault(t => t.NormalizedKey == key && t.Scope == TermScope.Global && t.ScopeKey.Length == 0);
                var term = existing ?? new LexiconTerm(Guid.NewGuid(), written, key, TermSource.Manual, TermScope.Global, "",
                    EntryStatus.Active, localOnly, false, 1, nowUtc, nowUtc, []);
                if (existing == null) _terms.Add(term);

                if (heard.Length > 0 && !heard.Equals(written, StringComparison.OrdinalIgnoreCase))
                {
                    bool hasRel = _relations.Any(r => r.Heard.Equals(heard, StringComparison.OrdinalIgnoreCase) &&
                        r.Scope == TermScope.Global && r.ScopeKey.Length == 0);
                    if (!hasRel)
                    {
                        _relations.Add(new LexiconRelation(Guid.NewGuid(), heard, term.TermId, term.Written,
                            TermScope.Global, "", EntryStatus.Active, AlwaysReplace: true, TermSource.Manual, [], nowUtc));
                    }
                }
                migrated++;
            }
            SaveLocked();
            return migrated;
        }
    }

    /// <summary>
    /// Section 17-18: Observe a verified external edit (F -> U) with R/F attribution.
    /// Returns true if a term or relation was created/promoted/paused.
    /// </summary>
    public bool ObserveExternalEdit(
        Guid resultId,
        string rawText,
        string deliveredText,
        string observedText,
        string appName,
        string? projectName,
        DateTimeOffset nowUtc,
        Guid[]? appliedRelationIds = null)
    {
        var diff = ExtractSingleWordDiff(deliveredText, observedText);
        if (diff == null) return false;

        string from = diff.OldSpan;
        string to = diff.NewSpan;

        // 1. Attribution check (R vs F vs U): if R already had `to`, then LLM or a local rule broke it!
        bool rawAlreadyHadTarget = rawText.Contains(to, StringComparison.OrdinalIgnoreCase) &&
                                   !deliveredText.Contains(to, StringComparison.OrdinalIgnoreCase);
        if (rawAlreadyHadTarget)
        {
            // Pause offending relation if one fired, NEVER blame ASR!
            if (appliedRelationIds is { Length: > 0 })
            {
                bool pausedAny = false;
                lock (_gate)
                {
                    foreach (var rid in appliedRelationIds)
                    {
                        var rel = _relations.FirstOrDefault(r => r.RelationId == rid &&
                            r.Written.Equals(from, StringComparison.OrdinalIgnoreCase));
                        if (rel != null && rel.Status != EntryStatus.Paused)
                        {
                            ReplaceRelationLocked(rid, rel with { Status = EntryStatus.Paused });
                            pausedAny = true;
                        }
                    }
                    if (pausedAny) SaveLocked();
                }
                return pausedAny;
            }
            return false;
        }

        // 2. Negative feedback check: if an applied auto-relation produced `from` and user reverted it to `to`
        if (appliedRelationIds is { Length: > 0 })
        {
            lock (_gate)
            {
                var reverted = _relations.FirstOrDefault(r => appliedRelationIds.Contains(r.RelationId) &&
                    r.Written.Equals(from, StringComparison.OrdinalIgnoreCase) &&
                    r.Heard.Equals(to, StringComparison.OrdinalIgnoreCase));
                if (reverted != null)
                {
                    // Pause ONLY the bad relation, leaving the standard term itself untouched!
                    ReplaceRelationLocked(reverted.RelationId, reverted with { Status = EntryStatus.Paused });
                    SaveLocked();
                    return true;
                }
            }
        }

        // 3. Classify the edit (filters out product swaps, time/money, negation, mixed translation)
        var cls = PhoneticMatcher.Classify(from, to);
        if (cls == EditClassification.Rejected) return false;

        lock (_gate)
        {
            if (_deletedKeys.Contains(NormalizeKey(to))) return false;
            if (cls is EditClassification.HighConfidencePhoneticTech or EditClassification.TechnicalSpellingVariant)
            {
                // High-confidence English/tech term -> 1st reliable edit activates globally as soft hint!
                var term = UpsertTermLocked(to, TermSource.Auto, TermScope.Global, "", EntryStatus.Active, resultId, nowUtc);
                UpsertRelationLocked(from, term, TermScope.Global, "", EntryStatus.Active, TermSource.Auto, resultId, nowUtc);
                SaveLocked();
                return true;
            }

            if (cls == EditClassification.ChineseHomophone)
            {
                // Chinese homophone -> narrow scope (Project > App), Candidate on 1st ResultId, Active on 2nd independent ResultId!
                var scope = !string.IsNullOrWhiteSpace(projectName) ? TermScope.Project : TermScope.App;
                string scopeKey = !string.IsNullOrWhiteSpace(projectName) ? projectName! : appName;
                var existing = _terms.FirstOrDefault(t => t.NormalizedKey == NormalizeKey(to) &&
                    t.Scope == scope && t.ScopeKey.Equals(scopeKey, StringComparison.OrdinalIgnoreCase));

                if (existing != null && existing.Status is EntryStatus.Paused or EntryStatus.Disabled)
                    return false;

                var evidence = existing?.EvidenceResultIds ?? [];
                if (evidence.Contains(resultId))
                    return false; // Same ResultId never counts twice!

                var nextEvidence = evidence.Append(resultId).ToArray();
                var nextStatus = nextEvidence.Length >= 2 ? EntryStatus.Active : EntryStatus.Candidate;
                var term = UpsertTermLocked(to, TermSource.Auto, scope, scopeKey, nextStatus, resultId, nowUtc);
                UpsertRelationLocked(from, term, scope, scopeKey, nextStatus, TermSource.Auto, resultId, nowUtc);
                SaveLocked();
                return true;
            }
        }
        return false;
    }

    /// <summary>
    /// Section 19: Explicit "Remember" via floating pill (Plan A) or global hotkey (Plan B).
    /// - Always saves the selected standard word immediately.
    /// - Only creates a soft relation when exact position alignment inside the original span succeeds
    ///   AND semantic filter passes (e.g. 千问 -> DeepSeek saves DeepSeek only, never binds alias).
    /// </summary>
    public RememberReceipt? RememberExplicit(
        string selectedWord,
        Guid? resultId,
        string? originalInsertedText,
        string? currentObservedText,
        int? selectionStartInObserved,
        string appName,
        string? projectName,
        DateTimeOffset nowUtc)
    {
        string clean = selectedWord.Trim();
        if (clean.Length is < 1 or > 64 || clean.Contains('\n') || PersonalAI.Sensitive(clean))
            return null;

        bool isAsciiTech = clean.Any(char.IsAsciiLetter) && !clean.Any(c => c is >= '\u4e00' and <= '\u9fff');
        var scope = isAsciiTech ? TermScope.Global : (!string.IsNullOrWhiteSpace(projectName) ? TermScope.Project : TermScope.App);
        string scopeKey = scope == TermScope.Global ? "" : (!string.IsNullOrWhiteSpace(projectName) ? projectName! : appName);

        // Attempt exact positional alignment ONLY when all 4 signals are available
        string? alignedOld = null;
        if (!string.IsNullOrEmpty(originalInsertedText) && !string.IsNullOrEmpty(currentObservedText) &&
            selectionStartInObserved is >= 0)
        {
            alignedOld = AlignOldWordByPosition(originalInsertedText, currentObservedText, clean, selectionStartInObserved.Value);
            if (alignedOld != null && !PhoneticMatcher.CanBindExplicitRelation(alignedOld, clean))
                alignedOld = null; // e.g. 千问 -> DeepSeek: save DeepSeek only, never bind alias!
        }

        lock (_gate)
        {
            string key = NormalizeKey(clean);
            _deletedKeys.Remove(key);
            var existingTerm = _terms.FirstOrDefault(t => t.NormalizedKey == key && t.Scope == scope &&
                t.ScopeKey.Equals(scopeKey, StringComparison.OrdinalIgnoreCase));
            bool createdTerm = existingTerm == null;
            var term = UpsertTermLocked(clean, TermSource.Remembered, scope, scopeKey, EntryStatus.Active, resultId, nowUtc);

            Guid? relId = null;
            bool createdRel = false;
            if (alignedOld != null && !alignedOld.Equals(clean, StringComparison.OrdinalIgnoreCase))
            {
                var existingRel = _relations.FirstOrDefault(r =>
                    r.Heard.Equals(alignedOld, StringComparison.OrdinalIgnoreCase) &&
                    r.Scope == scope && r.ScopeKey.Equals(scopeKey, StringComparison.OrdinalIgnoreCase));
                createdRel = existingRel == null;
                var rel = UpsertRelationLocked(alignedOld, term, scope, scopeKey, EntryStatus.Active, TermSource.Remembered, resultId, nowUtc);
                relId = rel.RelationId;
            }
            SaveLocked();
            return new(term.TermId, relId, term.Written, alignedOld, createdTerm, createdRel);
        }
    }

    public bool UndoRemember(RememberReceipt receipt)
    {
        lock (_gate)
        {
            bool changed = false;
            if (receipt.CreatedRelation && receipt.RelationId.HasValue)
                changed |= _relations.RemoveAll(r => r.RelationId == receipt.RelationId.Value) > 0;
            if (receipt.CreatedTerm)
                changed |= _terms.RemoveAll(t => t.TermId == receipt.TermId && t.Source != TermSource.Manual) > 0;
            if (changed) SaveLocked();
            return changed;
        }
    }

    /// <summary>Remove unconfirmed candidate evidence linked to a deleted history item.</summary>
    public void RemoveUnconfirmedEvidence(Guid resultId)
    {
        lock (_gate)
        {
            bool changed = false;
            for (int i = _terms.Count - 1; i >= 0; i--)
            {
                var t = _terms[i];
                if (t.Status == EntryStatus.Candidate && t.EvidenceResultIds.Contains(resultId))
                {
                    var rem = t.EvidenceResultIds.Where(id => id != resultId).ToArray();
                    if (rem.Length == 0) _terms.RemoveAt(i);
                    else _terms[i] = t with { EvidenceResultIds = rem };
                    changed = true;
                }
            }
            for (int i = _relations.Count - 1; i >= 0; i--)
            {
                var r = _relations[i];
                if (r.Status == EntryStatus.Candidate && r.EvidenceResultIds.Contains(resultId))
                {
                    var rem = r.EvidenceResultIds.Where(id => id != resultId).ToArray();
                    if (rem.Length == 0) _relations.RemoveAt(i);
                    else _relations[i] = r with { EvidenceResultIds = rem };
                    changed = true;
                }
            }
            if (changed) SaveLocked();
        }
    }

    public void PauseRelation(Guid relationId)
    {
        lock (_gate)
        {
            var r = _relations.FirstOrDefault(x => x.RelationId == relationId);
            if (r == null) return;
            ReplaceRelationLocked(relationId, r with { Status = EntryStatus.Paused });
            SaveLocked();
        }
    }

    public void DeleteTerm(Guid termId)
    {
        lock (_gate)
        {
            var removed = _terms.Where(t => t.TermId == termId).ToArray();
            foreach (var t in removed)
                _deletedKeys.Add(t.NormalizedKey);
            _terms.RemoveAll(t => t.TermId == termId);
            _relations.RemoveAll(r => r.TermId == termId);
            SaveLocked();
        }
    }

    /// <summary>Synchronizes deletion from legacy sidebar dictionary list directly into UnifiedLexicon.</summary>
    public bool DeleteByWordRule(string heard, string written)
    {
        string key = NormalizeKey(written);
        string cleanHeard = heard.Trim();
        lock (_gate)
        {
            bool changed = false;
            if (!string.IsNullOrEmpty(cleanHeard) && !cleanHeard.Equals(written.Trim(), StringComparison.OrdinalIgnoreCase))
                changed |= _relations.RemoveAll(r => r.Heard.Equals(cleanHeard, StringComparison.OrdinalIgnoreCase) &&
                    NormalizeKey(r.Written) == key) > 0;
            bool hasOtherRel = _relations.Any(r => NormalizeKey(r.Written) == key);
            if (!hasOtherRel || cleanHeard.Equals(written.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                changed |= _terms.RemoveAll(t => t.NormalizedKey == key) > 0;
                changed |= _relations.RemoveAll(r => NormalizeKey(r.Written) == key) > 0;
                _deletedKeys.Add(key);
            }
            if (changed) SaveLocked();
            return changed;
        }
    }

    /// <summary>Synchronizes hotword toggle (cloud eligibility) for all matching entries in UnifiedLexicon.</summary>
    public bool SetTermLocalOnly(string written, bool localOnly)
    {
        string key = NormalizeKey(written);
        lock (_gate)
        {
            bool changed = false;
            for (int i = 0; i < _terms.Count; i++)
            {
                if (_terms[i].NormalizedKey == key && _terms[i].LocalOnly != localOnly)
                {
                    _terms[i] = _terms[i] with { LocalOnly = localOnly };
                    changed = true;
                }
            }
            if (changed) SaveLocked();
            return changed;
        }
    }

    public bool TogglePinTerm(Guid termId)
    {
        lock (_gate)
        {
            int idx = _terms.FindIndex(t => t.TermId == termId);
            if (idx < 0) return false;
            _terms[idx] = _terms[idx] with { Pinned = !_terms[idx].Pinned };
            SaveLocked();
            return true;
        }
    }

    public bool ToggleTermStatus(Guid termId)
    {
        lock (_gate)
        {
            int idx = _terms.FindIndex(t => t.TermId == termId);
            if (idx < 0) return false;
            var cur = _terms[idx];
            var next = cur.Status == EntryStatus.Active ? EntryStatus.Paused : EntryStatus.Active;
            _terms[idx] = cur with { Status = next };
            // Cascade pause/resume to all linked replacement relations so paused terms never replace!
            for (int i = 0; i < _relations.Count; i++)
            {
                if (_relations[i].TermId == termId && _relations[i].Status != EntryStatus.Disabled)
                    _relations[i] = _relations[i] with { Status = next };
            }
            SaveLocked();
            return true;
        }
    }

    public void ClearAutoLearned()
    {
        lock (_gate)
        {
            _terms.RemoveAll(t => t.Source == TermSource.Auto);
            _relations.RemoveAll(r => r.Source == TermSource.Auto);
            SaveLocked();
        }
    }

    public int LocalOnlyTermCount()
    {
        lock (_gate)
            return _terms.Count(t => t.Status == EntryStatus.Active && t.LocalOnly);
    }

    /// <summary>D30: One-click button allowing migrated legacy local-only terms to join cloud ASR/polishing.</summary>
    public int EnableMigratedTermsForCloud()
    {
        lock (_gate)
        {
            int count = 0;
            for (int i = 0; i < _terms.Count; i++)
            {
                if (_terms[i].Status == EntryStatus.Active && _terms[i].LocalOnly)
                {
                    _terms[i] = _terms[i] with { LocalOnly = false };
                    count++;
                }
            }
            if (count > 0) SaveLocked();
            return count;
        }
    }

    /// <summary>
    /// Migrates recognizable legacy MemoryBook notes (专名 / 纠错) into UnifiedLexicon while preserving
    /// prior cloud-sharing bounds (localOnly) and returning unclassified notes for exportable backup.
    /// </summary>
    public (int MigratedCount, PersonalNote[] Unclassified) MigrateLegacyNotes(
        PersonalNote[] notes,
        bool localOnly,
        DateTimeOffset nowUtc)
    {
        if (notes.Length == 0) return (0, []);
        int migrated = 0;
        var unclassified = new List<PersonalNote>();

        foreach (var note in notes)
        {
            if (note is not { Valid: true } || PersonalAI.Sensitive(note.Name) || PersonalAI.Sensitive(note.Value))
            {
                unclassified.Add(note);
                continue;
            }

            if (note.Kind == "专名" && note.Value.Trim().Length is >= 1 and <= 64)
            {
                AddManual(note.Value.Trim(), TermScope.Global, "", localOnly: localOnly, pinned: false, nowUtc: nowUtc);
                migrated++;
            }
            else if (note.Kind == "纠错" && note.Name.Trim().Length is >= 2 and <= 48 && note.Value.Trim().Length is >= 1 and <= 64)
            {
                AddManualRelation(note.Name.Trim(), note.Value.Trim(), alwaysReplace: false,
                    TermScope.Global, "", localOnly: localOnly, nowUtc: nowUtc);
                migrated++;
            }
            else
            {
                unclassified.Add(note);
            }
        }

        return (migrated, unclassified.ToArray());
    }

    /// <summary>
    /// D22 & D29: Select eligible standard terms for cloud ASR/Polish within provider capacity.
    /// Priority: Pinned > 24h newly remembered/confirmed > Current scope > Recent high-freq.
    /// Recent context terms can ONLY boost priority of ALREADY eligible active terms.
    /// </summary>
    public CloudTermBudget SelectForCloud(
        string appName,
        string? projectName,
        int maxCapacity,
        DateTimeOffset nowUtc,
        HashSet<string>? recentTermBoost = null)
    {
        lock (_gate)
        {
            var eligible = _terms
                .Where(t => t.Status == EntryStatus.Active && !t.LocalOnly && MatchesScope(t.Scope, t.ScopeKey, appName, projectName))
                .ToList();

            // Deduplicate by NormalizedKey, preferring narrow scope and Manual source
            var deduped = eligible
                .GroupBy(t => t.NormalizedKey, StringComparer.Ordinal)
                .Select(g => g
                    .OrderByDescending(t => t.Scope == TermScope.Project ? 2 : t.Scope == TermScope.App ? 1 : 0)
                    .ThenByDescending(t => t.Source == TermSource.Manual ? 2 : t.Source == TermSource.Remembered ? 1 : 0)
                    .ThenByDescending(t => t.LastConfirmedUtc)
                    .First())
                .ToList();

            int total = deduped.Count;
            if (maxCapacity <= 0) return new([], total, 0, total);

            var recentCutoff = nowUtc - TimeSpan.FromHours(24);
            var ordered = deduped
                .OrderByDescending(t => t.Pinned ? 1 : 0)
                .ThenByDescending(t => t.LastConfirmedUtc >= recentCutoff && t.Source is TermSource.Remembered or TermSource.Auto ? 1 : 0)
                .ThenByDescending(t => recentTermBoost != null && recentTermBoost.Contains(t.Written) ? 1 : 0)
                .ThenByDescending(t => t.Scope == TermScope.Project ? 2 : t.Scope == TermScope.App ? 1 : 0)
                .ThenByDescending(t => t.UseCount)
                .ThenByDescending(t => t.LastConfirmedUtc)
                .ThenBy(t => t.Written, StringComparer.Ordinal)
                .Take(maxCapacity)
                .Select(t => t.Written)
                .ToArray();

            return new(ordered, total, ordered.Length, Math.Max(0, total - ordered.Length));
        }
    }

    private static readonly (string Heard, string Written, string[] PositiveCues, string[] NegativePatterns)[] BuiltInContextualHints =
    [
        (
            "千万", "千问",
            ["豆包", "模型", "语音", "识别", "阿里", "通义", "大模型", "千问", "DeepSeek", "Codex", "ChatGPT", "百炼", "热词", "Qwen", "ASR", "转写"],
            ["千万不要", "千万别", "千万不能", "千万不可", "千万要", "千万得", "千万需", "千万一定", "千万莫", "千万勿", "千万注意", "千万小心", "千万记得", "千万记住",
             "一千万", "两千万", "二千万", "三千万", "四千万", "五千万", "六千万", "七千万", "八千万", "九千万", "几千万", "上千万", "数千万", "有千万", "超千万", "近千万", "破千万", "达千万",
             "千万用户", "千万人", "千万级", "千万次", "千万个", "千万元", "千万块", "千万美", "千万年", "千万倍", "千万人口", "千万条", "千万行", "千万名", "千万份", "千万笔", "千万台", "千万家", "千万流量", "千万并发", "千万像素"]
        ),
        (
            "斗包", "豆包",
            ["模型", "语音", "识别", "字节", "千问", "大模型", "豆包", "DeepSeek", "Codex", "热词", "ASR"],
            []
        ),
        (
            "兜包", "豆包",
            ["模型", "语音", "识别", "字节", "千问", "大模型", "豆包", "DeepSeek", "Codex", "热词", "ASR"],
            []
        ),
        (
            "飞鼠", "飞书",
            ["文档", "消息", "群", "会议", "表格", "应用", "发给", "微信", "钉钉", "飞书", "多维表格"],
            ["动物", "松鼠", "哺乳", "老鼠", "野生", "森林", "滑翔"]
        )
    ];

    /// <summary>
    /// Section 16 supplement: Returns ONLY active relation hints whose `Heard` actually appears in current `rawText`,
    /// plus built-in context-gated homophone soft hints (e.g. 千万->千问 ONLY in AI/model context, never for 千万不要/千万要/一千万/千万用户).
    /// Propagates LocalOnly so TextPipelineV2 never leaks private local-only relations into cloud payloads.
    /// </summary>
    public MatchedHint[] MatchedHintsFor(string rawText, string appName, string? projectName, string[]? recentContext = null)
    {
        if (string.IsNullOrWhiteSpace(rawText)) return [];
        lock (_gate)
        {
            var termById = _terms.ToDictionary(t => t.TermId);
            var results = _relations
                .Where(r => r.Status == EntryStatus.Active &&
                            (!termById.TryGetValue(r.TermId, out var parent) || parent.Status == EntryStatus.Active) &&
                            MatchesScope(r.Scope, r.ScopeKey, appName, projectName) &&
                            rawText.Contains(r.Heard, StringComparison.OrdinalIgnoreCase) &&
                            !IsGuardedAmbiguousContext(r.Heard, r.Written, rawText))
                .GroupBy(r => r.Heard, StringComparer.OrdinalIgnoreCase)
                .Select(g => g.OrderByDescending(r => r.Source == TermSource.Manual ? 2 : 1)
                              .ThenByDescending(r => r.LastConfirmedUtc).First())
                .Select(r => new MatchedHint(r.Heard, r.Written,
                    LocalOnly: termById.TryGetValue(r.TermId, out var parent) && parent.LocalOnly))
                .Take(8)
                .ToList();

            var seenHeard = new HashSet<string>(results.Select(h => h.Heard), StringComparer.OrdinalIgnoreCase);
            string combinedContext = recentContext is { Length: > 0 }
                ? rawText + "\n" + string.Join("\n", recentContext)
                : rawText;

            bool hasQuotes = rawText.AsSpan().ContainsAny("“”「」\"'");
            foreach (var (heard, written, positiveCues, negativePatterns) in BuiltInContextualHints)
            {
                if (results.Count >= 8) break;
                if (seenHeard.Contains(heard)) continue;
                if (!rawText.Contains(heard, StringComparison.Ordinal)) continue;
                if (hasQuotes && IsQuotedToken(rawText, heard)) continue;

                // Respect user's explicit paused/disabled rule or ignored term
                bool blockedByUser = _relations.Any(r =>
                    r.Heard.Equals(heard, StringComparison.OrdinalIgnoreCase) &&
                    r.Written.Equals(written, StringComparison.OrdinalIgnoreCase) &&
                    r.Status is EntryStatus.Paused or EntryStatus.Disabled) ||
                    _terms.Any(t =>
                    t.NormalizedKey == NormalizeKey(written) &&
                    t.Status is EntryStatus.Paused or EntryStatus.Disabled) ||
                    _deletedKeys.Contains(NormalizeKey(written));
                if (blockedByUser) continue;

                if (negativePatterns.Any(neg => rawText.Contains(neg, StringComparison.Ordinal))) continue;
                if (IsGuardedAmbiguousContext(heard, written, rawText)) continue;

                bool hasCue = positiveCues.Any(cue => combinedContext.Contains(cue, StringComparison.OrdinalIgnoreCase));
                if (!hasCue) continue;

                results.Add(new MatchedHint(heard, written));
                seenHeard.Add(heard);
            }

            return results.ToArray();
        }
    }

    private static bool IsQuotedToken(string text, string token)
    {
        int idx = text.IndexOf(token, StringComparison.Ordinal);
        while (idx >= 0)
        {
            if (idx > 0 && idx + token.Length < text.Length)
            {
                char prev = text[idx - 1];
                char next = text[idx + token.Length];
                if ((prev is '“' or '「' or '"' or '\'') && (next is '”' or '」' or '"' or '\''))
                    return true;
            }
            idx = text.IndexOf(token, idx + token.Length, StringComparison.Ordinal);
        }
        return false;
    }

    private static bool IsGuardedAmbiguousContext(string heard, string written, string rawText)
    {
        if (heard.Equals("飞鼠", StringComparison.Ordinal) && written.Equals("飞书", StringComparison.Ordinal))
        {
            if (IsQuotedToken(rawText, heard)) return true;
            return BuiltInContextualHints[3].NegativePatterns.Any(neg => rawText.Contains(neg, StringComparison.Ordinal));
        }
        if (!heard.Equals("千万", StringComparison.Ordinal) || !written.Equals("千问", StringComparison.Ordinal))
            return false;
        if (IsQuotedToken(rawText, heard)) return true;
        var guard = BuiltInContextualHints[0].NegativePatterns;
        return guard.Any(neg => rawText.Contains(neg, StringComparison.Ordinal)) || IsPrecededByNumeral(rawText, heard);
    }

    private static bool IsPrecededByNumeral(string text, string token)
    {
        int idx = text.IndexOf(token, StringComparison.Ordinal);
        while (idx >= 0)
        {
            if (idx > 0)
            {
                char prev = text[idx - 1];
                if (char.IsAsciiDigit(prev) || "零〇一二两三四五六七八九十百几上数有超近破达".Contains(prev))
                    return true;
            }
            idx = text.IndexOf(token, idx + token.Length, StringComparison.Ordinal);
        }
        return false;
    }

    /// <summary>Explicitly mark a term (and any relations pointing to it) as Disabled/Ignored.</summary>
    public void IgnoreTerm(string written, DateTimeOffset? nowUtc = null)
    {
        string clean = written.Trim();
        if (clean.Length is < 1 or > 64) return;
        var now = nowUtc ?? DateTimeOffset.UtcNow;
        string key = NormalizeKey(clean);
        lock (_gate)
        {
            _deletedKeys.Add(key);
            bool found = false;
            for (int i = 0; i < _terms.Count; i++)
            {
                if (_terms[i].NormalizedKey == key)
                {
                    _terms[i] = _terms[i] with { Status = EntryStatus.Disabled, LastConfirmedUtc = now };
                    found = true;
                }
            }
            if (!found)
            {
                _terms.Add(new LexiconTerm(Guid.NewGuid(), clean, key, TermSource.Manual, TermScope.Global, "",
                    EntryStatus.Disabled, LocalOnly: true, Pinned: false, UseCount: 0, now, now, []));
            }
            for (int i = 0; i < _relations.Count; i++)
            {
                if (_relations[i].Written.Equals(clean, StringComparison.OrdinalIgnoreCase) ||
                    _relations[i].Heard.Equals(clean, StringComparison.OrdinalIgnoreCase))
                {
                    _relations[i] = _relations[i] with { Status = EntryStatus.Disabled, AlwaysReplace = false, LastConfirmedUtc = now };
                }
            }
            SaveLocked();
        }
    }

    /// <summary>Apply explicit `AlwaysReplace` rules locally and return applied relation IDs for negative-feedback tracking.</summary>
    public (string Text, Guid[] AppliedRelationIds) ApplyAlwaysReplace(string text, string appName, string? projectName)
    {
        if (string.IsNullOrEmpty(text)) return (text, []);
        lock (_gate)
        {
            var termById = _terms.ToDictionary(t => t.TermId);
            var rules = _relations
                .Where(r => r.Status == EntryStatus.Active && r.AlwaysReplace &&
                            (!termById.TryGetValue(r.TermId, out var parent) || parent.Status == EntryStatus.Active) &&
                            MatchesScope(r.Scope, r.ScopeKey, appName, projectName) &&
                            !IsGuardedAmbiguousContext(r.Heard, r.Written, text))
                .OrderByDescending(r => r.Heard.Length)
                .ToArray();
            if (rules.Length == 0) return (text, []);

            string result = text;
            var applied = new List<Guid>();
            foreach (var r in rules)
            {
                if (result.Contains(r.Heard, StringComparison.OrdinalIgnoreCase))
                {
                    result = result.Replace(r.Heard, r.Written, StringComparison.OrdinalIgnoreCase);
                    applied.Add(r.RelationId);
                }
            }
            return (result, applied.ToArray());
        }
    }

    private static bool MatchesScope(TermScope scope, string scopeKey, string appName, string? projectName) => scope switch
    {
        TermScope.Global => true,
        TermScope.App => string.Equals(scopeKey, appName, StringComparison.OrdinalIgnoreCase),
        TermScope.Project => !string.IsNullOrWhiteSpace(projectName) &&
                             string.Equals(scopeKey, projectName, StringComparison.OrdinalIgnoreCase),
        _ => false
    };

    /// <summary>
    /// Extracts a single word-bounded substitution between `before` and `after`.
    /// Supports long tech identifiers (SessionCoordinator, C++, .NET, GPT-5) without a 12-char cap or fixed 75% untouched threshold.
    /// </summary>
    public static ObservationDiff? ExtractSingleWordDiff(string before, string after)
    {
        if (string.IsNullOrWhiteSpace(before) || string.IsNullOrWhiteSpace(after) || before == after)
            return null;

        int prefix = 0;
        int minLen = Math.Min(before.Length, after.Length);
        while (prefix < minLen && before[prefix] == after[prefix]) prefix++;

        int bEnd = before.Length;
        int aEnd = after.Length;
        while (bEnd > prefix && aEnd > prefix && before[bEnd - 1] == after[aEnd - 1])
        {
            bEnd--;
            aEnd--;
        }

        // Expand across contiguous ASCII tech identifier chars (e.g. Keyles -> Keyless, C -> C++, .NET)
        while (prefix > 0 && IsTechChar(before[prefix - 1]) && IsTechChar(after[prefix - 1])) prefix--;
        while (bEnd < before.Length && aEnd < after.Length && IsTechChar(before[bEnd]) && IsTechChar(after[aEnd]))
        {
            bEnd++;
            aEnd++;
        }

        // For 1-character Han homophone edits (e.g. "项目叫云洲" -> "项目叫云舟"),
        // expand 1 non-particle Han character to the left or right so the 2-char name ("云洲" -> "云舟") is captured!
        if (bEnd - prefix == 1 && aEnd - prefix == 1 && IsHanChar(before[prefix]) && IsHanChar(after[prefix]))
        {
            if (prefix > 0 && IsHanNameChar(before[prefix - 1]) && before[prefix - 1] == after[prefix - 1])
                prefix--;
            else if (bEnd < before.Length && aEnd < after.Length && IsHanNameChar(before[bEnd]) && before[bEnd] == after[aEnd])
            {
                bEnd++;
                aEnd++;
            }
        }

        string oldSpan = before[prefix..bEnd].Trim();
        string newSpan = after[prefix..aEnd].Trim();
        if (oldSpan.Length < 1 || newSpan.Length < 1 || oldSpan.Length > 48 || newSpan.Length > 48)
            return null;
        if (oldSpan.Contains('\n') || newSpan.Contains('\n'))
            return null;

        // Guard against full-sentence rewrite (multiple punctuation marks inside the changed span)
        if (oldSpan.Count(c => c is '，' or '。' or '！' or '？' or ',') >= 1 ||
            newSpan.Count(c => c is '，' or '。' or '！' or '？' or ',') >= 1)
            return null;

        return new(oldSpan, newSpan, prefix, bEnd - prefix);
    }

    /// <summary>
    /// Aligns the selected new word in `observed` to its exact corresponding old span in `original`
    /// using the selection offset — correctly disambiguating duplicate occurrences in the same sentence
    /// and supporting wider surrounding textbox slices.
    /// </summary>
    public static string? AlignOldWordByPosition(string original, string observed, string selectedWord, int selStart)
    {
        if (selStart < 0 || selStart + selectedWord.Length > observed.Length) return null;
        if (!observed.AsSpan(selStart, selectedWord.Length).Equals(selectedWord.AsSpan(), StringComparison.Ordinal))
            return null;

        // 1. Exact span match (when observed == edited original span)
        string leftCtx = observed[..selStart];
        string rightCtx = observed[(selStart + selectedWord.Length)..];

        int leftMatch = 0;
        while (leftMatch < leftCtx.Length && leftMatch < original.Length && leftCtx[leftMatch] == original[leftMatch])
            leftMatch++;

        int rightMatch = 0;
        while (rightMatch < rightCtx.Length && rightMatch < original.Length - leftMatch &&
               rightCtx[^(rightMatch + 1)] == original[^(rightMatch + 1)])
            rightMatch++;

        bool leftAnchored = leftCtx.Length == 0 || leftMatch == leftCtx.Length;
        bool rightAnchored = rightCtx.Length == 0 || rightMatch == rightCtx.Length;
        if (leftAnchored && rightAnchored)
        {
            int oldEnd = original.Length - rightMatch;
            if (oldEnd > leftMatch)
            {
                string oldSpan = original[leftMatch..oldEnd].Trim();
                if (oldSpan.Length is >= 1 and <= 48) return oldSpan;
            }
        }

        // 2. Wider textbox window anchor: match immediate left + right context anchors inside `original`
        string leftAnchor = leftCtx.Length > 6 ? leftCtx[^6..] : leftCtx;
        string rightAnchor = rightCtx.Length > 6 ? rightCtx[..6] : rightCtx;
        if (leftAnchor.Length < 2 && rightAnchor.Length < 2) return null;

        int startInOrig = 0;
        if (leftAnchor.Length >= 2)
        {
            int idx = original.IndexOf(leftAnchor, StringComparison.Ordinal);
            if (idx < 0 || original.IndexOf(leftAnchor, idx + 1, StringComparison.Ordinal) >= 0)
            {
                // Try shorter 3-char anchor if 6-char crossed textbox prefix boundary
                leftAnchor = leftCtx.Length > 3 ? leftCtx[^3..] : leftCtx;
                idx = leftAnchor.Length >= 2 ? original.IndexOf(leftAnchor, StringComparison.Ordinal) : -1;
                if (idx < 0 || original.IndexOf(leftAnchor, idx + 1, StringComparison.Ordinal) >= 0) return null;
            }
            startInOrig = idx + leftAnchor.Length;
        }

        int endInOrig = original.Length;
        if (rightAnchor.Length >= 2)
        {
            int idx = original.IndexOf(rightAnchor, startInOrig, StringComparison.Ordinal);
            if (idx < 0)
            {
                rightAnchor = rightCtx.Length > 3 ? rightCtx[..3] : rightCtx;
                idx = rightAnchor.Length >= 2 ? original.IndexOf(rightAnchor, startInOrig, StringComparison.Ordinal) : -1;
                if (idx < 0) return null;
            }
            endInOrig = idx;
        }

        if (endInOrig <= startInOrig) return null;
        string span = original[startInOrig..endInOrig].Trim();
        return span.Length is >= 1 and <= 48 ? span : null;
    }

    private static bool IsTechChar(char c) => char.IsAsciiLetterOrDigit(c) || c is '+' or '#' or '_' or '-' or '.';
    private static bool IsHanChar(char c) => c is >= '\u4e00' and <= '\u9fff';
    private static bool IsHanNameChar(char c) => IsHanChar(c) &&
        c is not ('的' or '了' or '是' or '叫' or '在' or '用' or '和' or '与' or '把' or '给' or '到' or '从' or '为' or '让' or '请' or '要' or '有' or '这' or '那');

    private LexiconTerm UpsertTermLocked(string written, TermSource source, TermScope scope, string scopeKey,
        EntryStatus status, Guid? resultId, DateTimeOffset nowUtc)
    {
        string key = NormalizeKey(written);
        var existing = _terms.FirstOrDefault(t => t.NormalizedKey == key && t.Scope == scope &&
            t.ScopeKey.Equals(scopeKey, StringComparison.OrdinalIgnoreCase));
        if (existing != null)
        {
            var ev = resultId.HasValue && !existing.EvidenceResultIds.Contains(resultId.Value)
                ? existing.EvidenceResultIds.Append(resultId.Value).ToArray()
                : existing.EvidenceResultIds;
            var mergedSource = existing.Source == TermSource.Manual ? TermSource.Manual
                : source == TermSource.Remembered ? TermSource.Remembered : existing.Source;
            var mergedStatus = existing.Status == EntryStatus.Active ? EntryStatus.Active : status;
            var updated = existing with
            {
                Written = written,
                Source = mergedSource,
                Status = mergedStatus,
                UseCount = existing.UseCount + 1,
                LastConfirmedUtc = nowUtc,
                EvidenceResultIds = ev
            };
            ReplaceTermLocked(existing.TermId, updated);
            return updated;
        }
        Guid[] initialEv = resultId.HasValue ? [resultId.Value] : [];
        var created = new LexiconTerm(Guid.NewGuid(), written, key, source, scope, scopeKey,
            status, LocalOnly: false, Pinned: false, UseCount: 1, nowUtc, nowUtc, initialEv);
        _terms.Add(created);
        return created;
    }

    private LexiconRelation UpsertRelationLocked(string heard, LexiconTerm term, TermScope scope, string scopeKey,
        EntryStatus status, TermSource source, Guid? resultId, DateTimeOffset nowUtc)
    {
        var existing = _relations.FirstOrDefault(r =>
            r.Heard.Equals(heard, StringComparison.OrdinalIgnoreCase) &&
            r.Scope == scope && r.ScopeKey.Equals(scopeKey, StringComparison.OrdinalIgnoreCase));
        if (existing != null)
        {
            var ev = resultId.HasValue && !existing.EvidenceResultIds.Contains(resultId.Value)
                ? existing.EvidenceResultIds.Append(resultId.Value).ToArray()
                : existing.EvidenceResultIds;
            var mergedStatus = existing.Status == EntryStatus.Active ? EntryStatus.Active : status;
            var updated = existing with
            {
                TermId = term.TermId,
                Written = term.Written,
                Status = mergedStatus,
                Source = existing.Source == TermSource.Manual ? TermSource.Manual : source,
                EvidenceResultIds = ev,
                LastConfirmedUtc = nowUtc
            };
            ReplaceRelationLocked(existing.RelationId, updated);
            return updated;
        }
        Guid[] initialEv = resultId.HasValue ? [resultId.Value] : [];
        var created = new LexiconRelation(Guid.NewGuid(), heard, term.TermId, term.Written, scope, scopeKey,
            status, AlwaysReplace: false, source, initialEv, nowUtc);
        _relations.Add(created);
        return created;
    }

    private void ReplaceTermLocked(Guid id, LexiconTerm next)
    {
        int idx = _terms.FindIndex(t => t.TermId == id);
        if (idx >= 0) _terms[idx] = next;
    }

    private void ReplaceRelationLocked(Guid id, LexiconRelation next)
    {
        int idx = _relations.FindIndex(r => r.RelationId == id);
        if (idx >= 0) _relations[idx] = next;
    }

    private void Load()
    {
        if (string.IsNullOrEmpty(_path) || !File.Exists(_path)) return;
        try
        {
            byte[] bytes = File.ReadAllBytes(_path);
            if (_unprotect != null) bytes = _unprotect(bytes);
            var snap = JsonSerializer.Deserialize<LexiconSnapshot>(bytes, Json);
            if (snap == null) return;
            _version = snap.Version;
            _terms.Clear();
            _terms.AddRange(snap.Terms ?? []);
            _relations.Clear();
            _relations.AddRange(snap.Relations ?? []);
            _deletedKeys.Clear();
            foreach (var k in snap.DeletedKeys ?? [])
                if (!string.IsNullOrWhiteSpace(k)) _deletedKeys.Add(k);
            _legacyWordsMigrated = snap.LegacyWordsMigrated;
        }
        catch { /* Never overwrite unreadable lexicon file with empty data. */ }
    }

    private void SaveLocked()
    {
        _version++;
        if (string.IsNullOrEmpty(_path)) return;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(_path))!);
            var snap = new LexiconSnapshot(_version, _terms.ToArray(), _relations.ToArray(), _deletedKeys.ToArray(), _legacyWordsMigrated);
            byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(snap, Json);
            if (_protect != null) bytes = _protect(bytes);
            string tmp = _path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            File.WriteAllBytes(tmp, bytes);
            File.Move(tmp, _path, true);
        }
        catch { /* Storage failure never crashes dictation. */ }
    }
}
