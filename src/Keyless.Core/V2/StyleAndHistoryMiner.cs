using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Keyless.Core.V2;

public sealed record LearnedHabitItem(
    string Id,
    string ScopeLabel,
    string Description,
    bool Locked,
    int EvidenceCount);

public sealed record SceneStyleProfile(
    ToneScene Scene,
    bool? PreferOmitPeriod = null,
    bool? PreferCompactMixed = null,
    bool? PreferConcise = null,
    bool? PreferShortParagraphs = null,
    string[]? ProtectedIdioms = null,
    bool LockedOmitPeriod = false,
    bool LockedCompactMixed = false,
    bool LockedIdioms = false,
    int SamplesAnalyzed = 0);

public sealed record MinedTermBoost(string Term, string AppName, int DistinctSessions, int TotalHits);

/// <summary>
/// Default-ON bounded implicit style learner &amp; S/A/C 3-tier history miner (v2.2 Improvement 4):
/// - S-tier truth: explicit external edits (U vs F/R) -> high confidence style &amp; idiom evidence.
/// - A-tier consensus: English/technical terms appearing >= 3 times across >= 2 distinct sessions/days
///   with zero reverts -> per-app hotword ranking boost.
/// - C-tier isolated singletons: NEVER promoted to dictionary (prevents unedited ASR typo pollution!).
/// - Strictly bounded to 5 style dimensions + <= 100-char prompt summary; never alters facts or stance.
/// </summary>
public sealed partial class StyleAndHistoryMiner
{
    public const int MaxPromptHintChars = 100;
    public const int MinPeriodDeleteEvidence = 3;
    public const int MinConsensusTermHits = 3;
    public const int MinConsensusDistinctSessions = 2;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    // Common Chinese conversational idioms users frequently want preserved instead of sanitized into stiff prose
    private static readonly string[] TrackedIdioms =
    [
        "辛苦", "收到", "先这样", "对齐一下", "麻烦", "跑一遍", "看一下", "挺好的", "没问题", "稍等", "回头", "搞定"
    ];

    [GeneratedRegex(@"(?:\.NET|C\+\+|C#|[A-Za-z][A-Za-z0-9_.-]{2,32})")]
    private static partial Regex EnglishTechToken();

    private static readonly HashSet<string> CommonEnglishStopWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "the", "and", "for", "that", "this", "with", "from", "have", "will", "you", "are", "was", "not", "but", "can", "all", "one", "out", "get", "use"
    };

    private sealed record PersistedStyle(
        bool AutoLearnEnabled,
        Dictionary<string, SceneStyleProfile> Scenes,
        int LastHistoryCount);

    private readonly Lock _gate = new();
    private readonly string? _path;
    private readonly Func<byte[], byte[]>? _protect;
    private readonly Func<byte[], byte[]>? _unprotect;
    private readonly Dictionary<ToneScene, SceneStyleProfile> _profiles = new();
    private bool _autoLearnEnabled = true;
    private int _lastHistoryCount;

    public bool AutoLearnEnabled
    {
        get { lock (_gate) return _autoLearnEnabled; }
        set
        {
            lock (_gate)
            {
                if (_autoLearnEnabled == value) return;
                _autoLearnEnabled = value;
                SaveLocked();
            }
        }
    }

    public StyleAndHistoryMiner(string? path = null, Func<byte[], byte[]>? protect = null, Func<byte[], byte[]>? unprotect = null)
    {
        _path = path;
        _protect = protect;
        _unprotect = unprotect;
        if (path != null) Load();
    }

    /// <summary>
    /// Runs offline local mining over encrypted HistoryStore entries using S/A/C confidence filtering.
    /// Raw history never leaves the device; only tiny bounded style flags and per-app term boosts are produced.
    /// </summary>
    public void RefreshFromHistory(HistoryStore history, DateTimeOffset nowUtc, UnifiedLexicon? lexicon = null)
    {
        lock (_gate)
        {
            if (!_autoLearnEnabled) return;
        }

        var page = history.Search(null, 0, 100, nowUtc);
        var entries = page.Items;
        if (entries.Length == 0) return;

        // Group confirmed/app-applied entries by ToneScene
        var byScene = new Dictionary<ToneScene, List<HistoryEntry>>();
        foreach (var e in entries)
        {
            if (e.Disposition is not (DeliveryDisposition.Confirmed or DeliveryDisposition.AppApplied)) continue;
            var tone = WindowContextExtractor.DetectToneScene(e.AppName.ToLowerInvariant(), e.WindowTitle);
            if (!byScene.TryGetValue(tone, out var list))
            {
                list = [];
                byScene[tone] = list;
            }
            list.Add(e);
        }

        lock (_gate)
        {
            foreach (var (scene, list) in byScene)
            {
                _profiles.TryGetValue(scene, out var existing);
                existing ??= new SceneStyleProfile(scene);

                // 1. S-tier truth: Ending period deletions (F ends with '。' and U removed it)
                int periodDeleted = 0;
                int periodKept = 0;
                int spaceRemoved = 0;
                int spaceAdded = 0;
                foreach (var e in list)
                {
                    if (!string.IsNullOrWhiteSpace(e.ObservedUpdate))
                    {
                        string f = e.FinalText.Trim();
                        string u = e.ObservedUpdate.Trim();
                        if (f.EndsWith('。') && !u.EndsWith('。') && u.Length >= f.Length - 2)
                            periodDeleted++;
                        else if (u.EndsWith('。'))
                            periodKept++;

                        int fSpaces = CountCjkLatinSpaces(f);
                        int uSpaces = CountCjkLatinSpaces(u);
                        if (fSpaces > uSpaces) spaceRemoved++;
                        else if (uSpaces > fSpaces) spaceAdded++;
                    }
                }

                bool? preferOmit = existing.LockedOmitPeriod
                    ? existing.PreferOmitPeriod
                    : periodDeleted >= MinPeriodDeleteEvidence && periodDeleted > periodKept ? true
                    : periodKept >= MinPeriodDeleteEvidence && periodKept > periodDeleted ? false
                    : existing.PreferOmitPeriod;

                bool? preferCompact = existing.LockedCompactMixed
                    ? existing.PreferCompactMixed
                    : spaceRemoved >= 3 && spaceRemoved > spaceAdded ? true
                    : spaceAdded >= 3 && spaceAdded > spaceRemoved ? false
                    : existing.PreferCompactMixed;

                // 2. Conciseness & paragraph rhythm (smooth multi-sample trend >= 8 entries)
                bool? preferConcise = existing.PreferConcise;
                bool? preferShortPara = existing.PreferShortParagraphs;
                if (list.Count >= 8)
                {
                    double avgLen = list.Average(e => (e.ObservedUpdate ?? e.FinalText).Length);
                    preferConcise = avgLen <= 22;
                    int withBreaks = list.Count(e => (e.ObservedUpdate ?? e.FinalText).Contains('\n'));
                    preferShortPara = withBreaks >= Math.Max(3, list.Count / 3);
                }

                // 3. Personal idiom preservation (appears >= 3 times in R and kept/restored in final/U)
                string[] idioms = existing.LockedIdioms
                    ? (existing.ProtectedIdioms ?? [])
                    : MineProtectedIdioms(list);

                _profiles[scene] = existing with
                {
                    PreferOmitPeriod = preferOmit,
                    PreferCompactMixed = preferCompact,
                    PreferConcise = preferConcise,
                    PreferShortParagraphs = preferShortPara,
                    ProtectedIdioms = idioms,
                    SamplesAnalyzed = list.Count
                };
            }

            _lastHistoryCount = page.TotalCount;
            SaveLocked();
        }

        // Slow-burn multi-day R -> U correction mining into UnifiedLexicon
        if (lexicon != null)
            MineSlowBurnCorrections(entries, lexicon, nowUtc);
    }

    /// <summary>
    /// Slow-burn R -> U miner: scans multi-session user edits from local encrypted history and feeds
    /// repeated phonetically valid corrections (>= 2 distinct ResultIds) gently into UnifiedLexicon.
    /// Respects all anti-poisoning rules (PhoneticMatcher) and paused/disabled terms.
    /// </summary>
    public static int MineSlowBurnCorrections(HistoryEntry[] entries, UnifiedLexicon lexicon, DateTimeOffset nowUtc)
    {
        var buckets = new Dictionary<(string From, string To, string App), List<HistoryEntry>>();
        foreach (var e in entries)
        {
            if (string.IsNullOrWhiteSpace(e.ObservedUpdate)) continue;
            if (e.Disposition is not (DeliveryDisposition.Confirmed or DeliveryDisposition.AppApplied)) continue;
            var diff = UnifiedLexicon.ExtractSingleWordDiff(e.FinalText, e.ObservedUpdate);
            if (diff == null) continue;
            if (PhoneticMatcher.Classify(diff.OldSpan, diff.NewSpan) == EditClassification.Rejected) continue;

            var key = (diff.OldSpan.ToLowerInvariant(), diff.NewSpan.ToLowerInvariant(), e.AppName.ToLowerInvariant());
            if (!buckets.TryGetValue(key, out var group))
            {
                group = [];
                buckets[key] = group;
            }
            if (group.All(x => x.ResultId != e.ResultId))
                group.Add(e);
        }

        int promoted = 0;
        foreach (var group in buckets.Values)
        {
            if (group.Count < 2) continue;
            foreach (var e in group)
            {
                if (lexicon.ObserveExternalEdit(e.ResultId, e.RawText, e.FinalText, e.ObservedUpdate!, e.AppName, null, nowUtc))
                    promoted++;
            }
        }
        return promoted;
    }

    /// <summary>
    /// A-tier consensus mining: returns technical/English terms stably appearing >= 3 times across
    /// >= 2 distinct sessions in the given app (never promotes C-tier single-occurrence typos!).
    /// </summary>
    public MinedTermBoost[] MineAppConsensusTerms(HistoryStore history, string appName, DateTimeOffset nowUtc, int maxTerms = 20)
    {
        if (string.IsNullOrWhiteSpace(appName)) return [];
        var page = history.Search(null, 0, 100, nowUtc);
        var stats = new Dictionary<string, (string Canonical, HashSet<Guid> Sessions, int Hits)>(StringComparer.OrdinalIgnoreCase);

        foreach (var e in page.Items)
        {
            if (!e.AppName.Equals(appName, StringComparison.OrdinalIgnoreCase)) continue;
            if (e.Disposition is not (DeliveryDisposition.Confirmed or DeliveryDisposition.AppApplied)) continue;
            if (e.HasDisputedEdit) continue;

            // Prefer S-tier user-edited U, otherwise confirmed F
            string text = e.ObservedUpdate ?? e.FinalText;
            var seenInEntry = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (Match m in EnglishTechToken().Matches(text))
            {
                string tok = m.Value.TrimEnd('.', ',', '-');
                if (tok.Length is < 2 or > 32) continue;
                if (CommonEnglishStopWords.Contains(tok)) continue;
                if (!seenInEntry.Add(tok)) continue;

                if (stats.TryGetValue(tok, out var cur))
                {
                    cur.Sessions.Add(e.SessionId);
                    stats[tok] = (cur.Canonical, cur.Sessions, cur.Hits + 1);
                }
                else
                {
                    stats[tok] = (tok, [e.SessionId], 1);
                }
            }
        }

        return stats.Values
            .Where(v => v.Hits >= MinConsensusTermHits && v.Sessions.Count >= MinConsensusDistinctSessions)
            .OrderByDescending(v => v.Sessions.Count)
            .ThenByDescending(v => v.Hits)
            .Take(maxTerms)
            .Select(v => new MinedTermBoost(v.Canonical, appName, v.Sessions.Count, v.Hits))
            .ToArray();
    }

    public SceneStyleProfile GetProfile(ToneScene scene)
    {
        lock (_gate)
            return _profiles.TryGetValue(scene, out var p) ? p : new SceneStyleProfile(scene);
    }

    /// <summary>
    /// Builds a compact, strictly bounded (<= 100 chars) style hint for the LLM prompt.
    /// </summary>
    public (string? StyleHint, string[] PreserveIdioms) BuildPromptGuidance(ToneScene scene)
    {
        lock (_gate)
        {
            if (!_autoLearnEnabled || !_profiles.TryGetValue(scene, out var p))
                return (null, []);

            var parts = new List<string>(4);
            if (p.PreferOmitPeriod == true) parts.Add("单句末省略句号");
            else if (p.PreferOmitPeriod == false) parts.Add("保留句末句号");
            if (p.PreferCompactMixed == true) parts.Add("中英间不加多余空格");
            if (p.PreferConcise == true) parts.Add("保持简短直接");
            if (p.PreferShortParagraphs == true) parts.Add("偏爱短段换行");

            string? hint = parts.Count == 0 ? null : string.Join("；", parts);
            if (hint != null && hint.Length > MaxPromptHintChars)
                hint = hint[..MaxPromptHintChars];

            return (hint, p.ProtectedIdioms ?? []);
        }
    }

    /// <summary>
    /// Transparent user-facing summary of learned habits ("Keyless 已摸清的个人习惯") for Settings UI.
    /// </summary>
    public LearnedHabitItem[] ListLearnedHabits()
    {
        lock (_gate)
        {
            var items = new List<LearnedHabitItem>();
            foreach (var p in _profiles.Values.OrderBy(v => v.Scene))
            {
                string label = SceneDisplayName(p.Scene);
                if (p.PreferOmitPeriod.HasValue)
                {
                    items.Add(new(
                        $"{p.Scene}:period",
                        label,
                        p.PreferOmitPeriod.Value ? "单句末尾习惯省略句号" : "单句末尾习惯保留句号",
                        p.LockedOmitPeriod,
                        p.SamplesAnalyzed));
                }
                if (p.PreferCompactMixed.HasValue)
                {
                    items.Add(new(
                        $"{p.Scene}:spacing",
                        label,
                        p.PreferCompactMixed.Value ? "中英文混排偏紧凑（不加空格）" : "中英文混排习惯留空格",
                        p.LockedCompactMixed,
                        p.SamplesAnalyzed));
                }
                if (p.ProtectedIdioms is { Length: > 0 })
                {
                    items.Add(new(
                        $"{p.Scene}:idioms",
                        label,
                        $"保留常用表达：{string.Join("、", p.ProtectedIdioms.Take(4))}",
                        p.LockedIdioms,
                        p.SamplesAnalyzed));
                }
            }
            return items.ToArray();
        }
    }

    public bool ToggleLockHabit(string habitId)
    {
        var split = habitId.Split(':');
        if (split.Length != 2 || !Enum.TryParse<ToneScene>(split[0], out var scene)) return false;
        lock (_gate)
        {
            if (!_profiles.TryGetValue(scene, out var p)) return false;
            _profiles[scene] = split[1] switch
            {
                "period" => p with { LockedOmitPeriod = !p.LockedOmitPeriod },
                "spacing" => p with { LockedCompactMixed = !p.LockedCompactMixed },
                "idioms" => p with { LockedIdioms = !p.LockedIdioms },
                _ => p
            };
            SaveLocked();
            return true;
        }
    }

    public bool ForgetHabit(string habitId)
    {
        var split = habitId.Split(':');
        if (split.Length != 2 || !Enum.TryParse<ToneScene>(split[0], out var scene)) return false;
        lock (_gate)
        {
            if (!_profiles.TryGetValue(scene, out var p)) return false;
            _profiles[scene] = split[1] switch
            {
                "period" => p with { PreferOmitPeriod = null, LockedOmitPeriod = false },
                "spacing" => p with { PreferCompactMixed = null, LockedCompactMixed = false },
                "idioms" => p with { ProtectedIdioms = [], LockedIdioms = false },
                _ => p
            };
            SaveLocked();
            return true;
        }
    }

    public void ResetAll()
    {
        lock (_gate)
        {
            _profiles.Clear();
            _lastHistoryCount = 0;
            SaveLocked();
        }
    }

    public static string SceneDisplayName(ToneScene scene) => scene switch
    {
        ToneScene.InstantChat => "即时聊天",
        ToneScene.AiCodingPrompt => "AI 编程 / Prompt",
        ToneScene.FormalEmail => "邮件与汇报",
        ToneScene.DocumentNotes => "文档与笔记",
        ToneScene.ShortSearch => "搜索与表单",
        _ => "通用场景"
    };

    private static string[] MineProtectedIdioms(List<HistoryEntry> entries)
    {
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var idiom in TrackedIdioms)
        {
            int hits = 0;
            foreach (var e in entries)
            {
                string effective = e.ObservedUpdate ?? e.FinalText;
                // S-tier bonus: user explicitly restored idiom into U after LLM dropped it from F
                if (!string.IsNullOrEmpty(e.ObservedUpdate) &&
                    e.RawText.Contains(idiom, StringComparison.Ordinal) &&
                    !e.FinalText.Contains(idiom, StringComparison.Ordinal) &&
                    e.ObservedUpdate.Contains(idiom, StringComparison.Ordinal))
                {
                    hits += 2;
                }
                else if (e.RawText.Contains(idiom, StringComparison.Ordinal) &&
                         effective.Contains(idiom, StringComparison.Ordinal))
                {
                    hits++;
                }
            }
            if (hits >= 3) counts[idiom] = hits;
        }
        return counts.OrderByDescending(kv => kv.Value).Take(5).Select(kv => kv.Key).ToArray();
    }

    private static int CountCjkLatinSpaces(string s)
    {
        int count = 0;
        for (int i = 1; i < s.Length - 1; i++)
        {
            if (s[i] != ' ') continue;
            bool leftCjk = s[i - 1] is >= '\u4e00' and <= '\u9fff';
            bool rightCjk = s[i + 1] is >= '\u4e00' and <= '\u9fff';
            bool leftAsc = char.IsAsciiLetterOrDigit(s[i - 1]);
            bool rightAsc = char.IsAsciiLetterOrDigit(s[i + 1]);
            if ((leftCjk && rightAsc) || (leftAsc && rightCjk)) count++;
        }
        return count;
    }

    private void Load()
    {
        if (string.IsNullOrEmpty(_path) || !File.Exists(_path)) return;
        try
        {
            byte[] bytes = File.ReadAllBytes(_path);
            if (_unprotect != null) bytes = _unprotect(bytes);
            var data = JsonSerializer.Deserialize<PersistedStyle>(bytes, Json);
            if (data == null) return;
            _autoLearnEnabled = data.AutoLearnEnabled;
            _lastHistoryCount = data.LastHistoryCount;
            _profiles.Clear();
            if (data.Scenes != null)
            {
                foreach (var (k, v) in data.Scenes)
                {
                    if (Enum.TryParse<ToneScene>(k, out var scene))
                        _profiles[scene] = v;
                }
            }
        }
        catch { /* Keep unreadable file untouched. */ }
    }

    private void SaveLocked()
    {
        if (string.IsNullOrEmpty(_path)) return;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(_path))!);
            var dict = _profiles.ToDictionary(kv => kv.Key.ToString(), kv => kv.Value);
            byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(new PersistedStyle(_autoLearnEnabled, dict, _lastHistoryCount), Json);
            if (_protect != null) bytes = _protect(bytes);
            string tmp = _path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            File.WriteAllBytes(tmp, bytes);
            File.Move(tmp, _path, true);
        }
        catch { /* Never block dictation on style save error. */ }
    }
}
