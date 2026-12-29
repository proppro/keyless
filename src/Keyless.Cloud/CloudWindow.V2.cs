using System.Security.Cryptography;
using System.Windows;
using System.Windows.Controls;
using Keyless.App.Native;
using Keyless.Core;
using Keyless.Core.V2;

namespace Keyless.App;

/// <summary>
/// Read-only state snapshot exposed for custom frontend redesigns (sidebar history, lexicon, habits, inbox, toggles).
/// </summary>
public sealed record V2FrontendState(
    bool GlobalSelectionPill,
    bool AutoStyleLearning,
    bool LocalVadTrim,
    bool EnableCursorContextL2,
    bool VoiceCommands,
    ContextLevel ContextLevel,
    HistoryRetention HistoryRetention,
    int ActiveContextSlots,
    int HistoryCount,
    int ActiveTermCount,
    int LearnedHabitCount,
    bool CanUndoRemember,
    string GptReasoningEffort = "low",
    string RememberShortcut = "Ctrl+Alt+Shift+R",
    int MigratedLocalOnlyCount = 0);

public partial class CloudWindow
{
    private UnifiedLexicon _v2Lexicon = new();
    private HistoryStore _v2History = new();
    private StyleAndHistoryMiner _v2StyleMiner = new();
    private readonly ContextResolver _v2Context = new();
    private readonly ResultInbox _v2Inbox = new();
    private readonly DiagnosticsRing _v2Diagnostics = new();
    private RememberReceipt? _lastRememberReceipt;
    private (Guid ResultId, string AppName, string RawText, string FinalText, int ClearGeneration, DateTimeOffset DeliveredUtc)? _lastExternalDelivery;
    private GlobalSelectionWatcher? _selectionWatcher;
    private GlobalRememberPill? _rememberPill;
    private System.Windows.Threading.DispatcherTimer? _selectionProbeTimer;

    /// <summary>Fired whenever v2.3 history, dictionary, style habits, inbox, or toggles change.</summary>
    public event Action? V2StateChanged;

    private static byte[] ProtectLocal(byte[] plain) =>
        ProtectedData.Protect(plain, null, DataProtectionScope.CurrentUser);

    private static byte[] UnprotectLocal(byte[] cipher) =>
        ProtectedData.Unprotect(cipher, null, DataProtectionScope.CurrentUser);

    private ContextLevel CurrentContextLevel() => _prefs.ContextMode switch
    {
        1 => ContextLevel.TermsOnly,
        2 => ContextLevel.Off,
        _ => ContextLevel.TermsAndSessionBody
    };

    private HistoryRetention CurrentHistoryRetention() => _prefs.HistoryRetentionDays switch
    {
        0 => HistoryRetention.Off,
        < 0 => HistoryRetention.Forever,
        _ => HistoryRetention.Days30
    };

    private void TryApplyPlanReasoningEffort()
    {
        try { _space.Plan.ReasoningEffort = _prefs.GptReasoningEffort; }
        catch (Exception ex) when (ConnectionStore.StorageError(ex))
        {
            /* Corrupted ChatGPT account file must never block app startup or other providers. */
        }
    }

    private void InitV2Engine(string root)
    {
        // Store v2 data strictly in user data directory (never inside portable install directory).
        _v2Lexicon = new UnifiedLexicon(Path.Combine(root, "lexicon-v2.dat"), ProtectLocal, UnprotectLocal);
        _v2History = new HistoryStore(Path.Combine(root, "history-v2.dat"), ProtectLocal, UnprotectLocal)
        {
            Retention = CurrentHistoryRetention()
        };
        _v2StyleMiner = new StyleAndHistoryMiner(Path.Combine(root, "style-v2.dat"), ProtectLocal, UnprotectLocal)
        {
            AutoLearnEnabled = _prefs.AutoStyleLearning
        };
        TryApplyPlanReasoningEffort();

        // D30: One-time idempotent migration of legacy words preserving prior cloud-sharing limits
        // so restarts never overwrite user pauses, deletions, or cloud-enable choices.
        _v2Lexicon.MigrateLegacyWordsOnce(_prefs.Words, _prefs.SharedNames, DateTimeOffset.UtcNow);

        // Migrate recognizable legacy MemoryBook notes into UnifiedLexicon (preserving D30 localOnly)
        // and write an export copy of unclassified notes for user safekeeping (real runtime only).
        var legacyNotes = _ai?.Memory.Notes ?? [];
        if (legacyNotes.Length > 0)
        {
            var (_, unclassified) = _v2Lexicon.MigrateLegacyNotes(legacyNotes, localOnly: true, DateTimeOffset.UtcNow);
            if (_useDevice && unclassified.Length > 0)
            {
                try
                {
                    string exportPath = Path.Combine(root, "legacy-notes-export.txt");
                    if (!File.Exists(exportPath))
                    {
                        var lines = unclassified.Select(n => $"[{n.Label}] {n.Name}: {n.Value}");
                        File.WriteAllLines(exportPath, lines);
                    }
                }
                catch { /* Export is best-effort only. */ }
            }
        }
    }

    private void InitGlobalSelectionWatcher()
    {
        if (!_useDevice || !_shell || _selectionWatcher != null) return;
        _selectionProbeTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(130) };
        _selectionProbeTimer.Tick += (_, _) =>
        {
            _selectionProbeTimer.Stop();
            TryShowGlobalRememberPill();
        };

        _selectionWatcher = new GlobalSelectionWatcher();
        _selectionWatcher.SelectionLikelyCompleted += () =>
        {
            if (_exiting || !_prefs.GlobalSelectionPill || Busy) return;
            Dispatcher.BeginInvoke(() =>
            {
                if (_exiting || !_prefs.GlobalSelectionPill || Busy) return;
                _selectionProbeTimer.Stop();
                _selectionProbeTimer.Start();
            });
        };
        _selectionWatcher.AltRightClicked += () =>
        {
            if (_exiting || !_prefs.GlobalSelectionPill || Busy) return;
            Dispatcher.BeginInvoke(() =>
            {
                if (_exiting || !_prefs.GlobalSelectionPill || Busy) return;
                _rememberPill?.Close();
                RememberFocusedSelection(allowClipboardFallback: true);
            });
        };
    }

    private void SyncGlobalSelectionWatcher()
    {
        if (_selectionWatcher == null) return;
        bool active = _useDevice && _shell && !_exiting && _prefs.GlobalSelectionPill;
        _selectionWatcher.SetEnabled(active);
        if (!active)
        {
            _selectionProbeTimer?.Stop();
            _rememberPill?.Close();
        }
    }

    private void DisposeGlobalSelectionWatcher()
    {
        _selectionProbeTimer?.Stop();
        _rememberPill?.Close();
        _rememberPill = null;
        _quickRememberMenu?.Close();
        _quickRememberMenu = null;
        _selectionWatcher?.Dispose();
        _selectionWatcher = null;
    }

    private void TryShowGlobalRememberPill()
    {
        if (_exiting || !_prefs.GlobalSelectionPill || Busy) return;
        // Zero clipboard touch on passive mouse selection — UIA TextPattern only.
        var focused = InputTarget.DictationWatch.TryReadFocusedSelection(allowClipboardFallback: false);
        if (focused == null || focused.Selected.Length > 36 || focused.Selected.Contains('\n')) return;
        if (InputTarget.IsOwnWindow(focused.WindowHandle)) return;

        string app = focused.ProcessName ?? "";
        string? alignedOld = TryResolveAlignedOldWord(focused, app, out _, out _);

        _rememberPill?.Close();
        var pill = new GlobalRememberPill(
            focused.Selected,
            alignedOld,
            focused.ScreenBounds,
            onLeftClick: () => ApplyRememberSelection(focused, forceScope: null, alwaysReplace: false),
            onRightClick: () => ShowQuickRememberMenuFor(focused, alignedOld, app));
        _rememberPill = pill;
        pill.Closed += (_, _) => { if (_rememberPill == pill) _rememberPill = null; };
        pill.Show();
    }

    private void SyncV2EnginePrefs()
    {
        _v2History.Retention = CurrentHistoryRetention();
        _v2StyleMiner.AutoLearnEnabled = _prefs.AutoStyleLearning;
        TryApplyPlanReasoningEffort();
        if (_shell && _hotkeys != null && _speech != null)
            _hotkeys.SetLearn(true, _prefs.RememberShortcut);
        SyncGlobalSelectionWatcher();
        if (ModelPicker.Child != null) SyncGptEffortButtons();
        if (OptionsHost.Child != null) SyncV2ReferenceControls();
        if (LexiconPane.Child != null) RefreshLexiconList();
        RefreshPool();
        V2StateChanged?.Invoke();
    }

    private void SyncGptEffortButtons()
    {
        if (ModelPicker.Child == null) return;
        string effort = ChatPlan.NormalizeReasoningEffort(_prefs.GptReasoningEffort);
        Models.GptEffortLow.IsChecked = effort == "low";
        Models.GptEffortMedium.IsChecked = effort == "medium";
        Models.GptEffortHigh.IsChecked = effort == "high";
    }

    private void GptEffortClick(object sender, RoutedEventArgs e)
    {
        if (sender is RadioButton { Tag: string tag })
            V2SetGptReasoningEffort(tag);
    }

    // ==================== Public Frontend Integration API (for new UI redesign) ====================

    public V2FrontendState V2GetStateSnapshot()
    {
        var now = DateTimeOffset.UtcNow;
        var lex = _v2Lexicon.Snapshot();
        var hist = _v2History.Search(null, 0, 1, now);
        return new V2FrontendState(
            GlobalSelectionPill: _prefs.GlobalSelectionPill,
            AutoStyleLearning: _prefs.AutoStyleLearning,
            LocalVadTrim: _prefs.LocalVadTrim,
            EnableCursorContextL2: _prefs.EnableCursorContextL2,
            VoiceCommands: _prefs.VoiceCommands,
            ContextLevel: CurrentContextLevel(),
            HistoryRetention: CurrentHistoryRetention(),
            ActiveContextSlots: _v2Context.ActiveSlotCount,
            HistoryCount: hist.TotalCount,
            ActiveTermCount: lex.Terms.Count(t => t.Status == EntryStatus.Active),
            LearnedHabitCount: _v2StyleMiner.ListLearnedHabits().Length,
            CanUndoRemember: _lastRememberReceipt != null,
            GptReasoningEffort: ChatPlan.NormalizeReasoningEffort(_prefs.GptReasoningEffort),
            RememberShortcut: string.IsNullOrWhiteSpace(_prefs.RememberShortcut) ? "Ctrl+Alt+Shift+R" : _prefs.RememberShortcut,
            MigratedLocalOnlyCount: _v2Lexicon.LocalOnlyTermCount());
    }

    public void V2SetGptReasoningEffort(string effort)
    {
        if (Busy) return;
        string normalized = ChatPlan.NormalizeReasoningEffort(effort);
        string label = normalized switch
        {
            "medium" => "ChatGPT 推理档位：中（均衡）",
            "high" => "ChatGPT 推理档位：高（深度，响应较慢）",
            _ => "ChatGPT 推理档位：低（默认，极速响应）"
        };
        Notify(SavePreferences(_prefs with { GptReasoningEffort = normalized }) ?? label);
        SyncV2EnginePrefs();
    }

    public void V2SetGlobalSelectionPill(bool enabled)
    {
        if (Busy) return;
        Notify(SavePreferences(_prefs with { GlobalSelectionPill = enabled }) ??
            (enabled ? "已开启全局划词浮标与 Alt+右键记住" : "已关闭全局划词浮标（仍可用快捷键记住）"));
        SyncV2EnginePrefs();
    }

    public void V2SetCursorContextL2(bool enabled)
    {
        if (Busy) return;
        Notify(SavePreferences(_prefs with { EnableCursorContextL2 = enabled }) ??
            (enabled ? "已开启 L2 白名单光标前 120 字只读续写" : "已关闭 L2 光标前文读取"));
        SyncV2EnginePrefs();
    }

    public void V2SetRememberShortcut(string shortcut)
    {
        if (Busy || string.IsNullOrWhiteSpace(shortcut)) return;
        string clean = shortcut.Trim();
        Notify(SavePreferences(_prefs with { RememberShortcut = clean }) ?? $"记住选词快捷键已切换为 {clean}");
        SyncV2EnginePrefs();
    }

    public int V2EnableMigratedTermsForCloud()
    {
        int count = _v2Lexicon.EnableMigratedTermsForCloud();
        if (count > 0) Notify($"已将 {count} 个旧迁移词条启用云端热词与拼写同步");
        SyncV2EnginePrefs();
        return count;
    }

    public void V2SetAutoStyleLearning(bool enabled)
    {
        if (Busy) return;
        Notify(SavePreferences(_prefs with { AutoStyleLearning = enabled }) ??
            (enabled ? "已开启无感风格学习" : "已暂停无感风格学习"));
        SyncV2EnginePrefs();
    }

    public void V2SetLocalVadTrim(bool enabled)
    {
        if (Busy) return;
        Notify(SavePreferences(_prefs with { LocalVadTrim = enabled }) ??
            (enabled ? "已开启本地静音裁切与空录拦截" : "已关闭本地静音裁切"));
        SyncV2EnginePrefs();
    }

    public void V2SetContextMode(ContextLevel level)
    {
        if (Busy) return;
        int code = level switch { ContextLevel.TermsOnly => 1, ContextLevel.Off => 2, _ => 0 };
        Notify(SavePreferences(_prefs with { ContextMode = code }) ??
            level switch { ContextLevel.TermsOnly => "上下文：仅带近期术语", ContextLevel.Off => "上下文：已关闭", _ => "上下文：智能分层（32槽多应用+强锚点12h）" });
        SyncV2EnginePrefs();
    }

    public void V2SetHistoryRetention(HistoryRetention retention)
    {
        if (Busy) return;
        int days = retention switch { HistoryRetention.Forever => -1, HistoryRetention.Off => 0, _ => 30 };
        Notify(SavePreferences(_prefs with { HistoryRetentionDays = days }) ??
            retention switch { HistoryRetention.Forever => "历史保留：永久保存（本机加密）", HistoryRetention.Off => "历史保留：已关闭记录", _ => "历史保留：默认 30 天" });
        SyncV2EnginePrefs();
    }

    public HistoryPage V2SearchHistory(string? query = null, int skip = 0, int take = 50) =>
        _v2History.Search(query, skip, take, DateTimeOffset.UtcNow);

    public bool V2DeleteHistory(Guid resultId)
    {
        bool ok = _v2History.Delete(resultId, _v2Lexicon, _v2Context);
        _v2Inbox.Discard(resultId);
        SyncV2EnginePrefs();
        return ok;
    }

    public void V2ClearHistory(bool alsoForgetAutoTerms = false)
    {
        _v2History.ClearAll(_v2Lexicon, alsoForgetAutoTerms, _v2Context);
        _v2Inbox.Clear();
        Notify(alsoForgetAutoTerms ? "已清空全部历史、待取箱并遗忘自动词" : "已清空本机听写历史与待取箱");
        SyncV2EnginePrefs();
    }

    public LexiconSnapshot V2GetLexiconSnapshot() => _v2Lexicon.Snapshot();

    public LexiconTerm V2AddManualTerm(string written, TermScope scope = TermScope.Global, string scopeKey = "", bool pinned = false)
    {
        var term = _v2Lexicon.AddManual(written, scope, scopeKey, pinned: pinned, nowUtc: DateTimeOffset.UtcNow);
        SyncV2EnginePrefs();
        return term;
    }

    public bool V2ToggleTermPin(Guid termId)
    {
        bool ok = _v2Lexicon.TogglePinTerm(termId);
        if (ok) SyncV2EnginePrefs();
        return ok;
    }

    public bool V2ToggleTermStatus(Guid termId)
    {
        bool ok = _v2Lexicon.ToggleTermStatus(termId);
        if (ok) SyncV2EnginePrefs();
        return ok;
    }

    public void V2DeleteTerm(Guid termId)
    {
        var target = _v2Lexicon.Snapshot().Terms.FirstOrDefault(t => t.TermId == termId);
        _v2Lexicon.DeleteTerm(termId);
        if (target != null)
        {
            var nextWords = _prefs.Words.Where(w => !w.Written.Equals(target.Written, StringComparison.OrdinalIgnoreCase)).ToArray();
            var nextShared = _prefs.SharedNames.Where(n => !n.Equals(target.Written, StringComparison.OrdinalIgnoreCase)).ToArray();
            if (nextWords.Length != _prefs.Words.Length || nextShared.Length != _prefs.SharedNames.Length)
                SavePreferences(_prefs.WithWords(nextWords) with { SharedNames = nextShared });
        }
        SyncV2EnginePrefs();
    }

    public bool V2UndoLastRemember()
    {
        if (_lastRememberReceipt == null) return false;
        bool ok = _v2Lexicon.UndoRemember(_lastRememberReceipt);
        _lastRememberReceipt = null;
        if (ok)
        {
            Notify("已撤回上次记住的词条");
            Overlay.ShowDone("已撤回记住", 1600);
        }
        SyncV2EnginePrefs();
        return ok;
    }

    public LearnedHabitItem[] V2ListLearnedHabits() => _v2StyleMiner.ListLearnedHabits();

    public void V2RefreshStyleFromHistory()
    {
        _v2StyleMiner.RefreshFromHistory(_v2History, DateTimeOffset.UtcNow, _v2Lexicon);
        SyncV2EnginePrefs();
    }

    public bool V2ToggleLockHabit(string habitId)
    {
        bool ok = _v2StyleMiner.ToggleLockHabit(habitId);
        if (ok) SyncV2EnginePrefs();
        return ok;
    }

    public bool V2ForgetHabit(string habitId)
    {
        bool ok = _v2StyleMiner.ForgetHabit(habitId);
        if (ok) SyncV2EnginePrefs();
        return ok;
    }

    public void V2ResetStyleLearning()
    {
        _v2StyleMiner.ResetAll();
        Notify("已重置全部自动学习的风格习惯");
        SyncV2EnginePrefs();
    }

    public ResultRecord[] V2GetResultInbox() => _v2Inbox.List(DateTimeOffset.UtcNow);
    public DiagnosticsRecord[] V2GetDiagnostics() => _v2Diagnostics.Snapshot();

    // ==================== Existing & Plain Reference UI Handlers ====================

    private void ToggleGlobalSelectionPillClick(object sender, RoutedEventArgs e) =>
        V2SetGlobalSelectionPill(Options.GlobalSelectionPillOption.IsChecked == true);

    private void ToggleCursorContextL2Click(object sender, RoutedEventArgs e) =>
        V2SetCursorContextL2(Options.CursorContextL2Option.IsChecked == true);

    private void V2RememberShortcutClick(object sender, RoutedEventArgs e)
    {
        if (sender is RadioButton { Tag: string shortcut })
            V2SetRememberShortcut(shortcut);
    }

    private void V2EnableMigratedClick(object sender, RoutedEventArgs e) => V2EnableMigratedTermsForCloud();

    private void ToggleAutoStyleClick(object sender, RoutedEventArgs e) =>
        V2SetAutoStyleLearning(Options.AutoStyleOption.IsChecked == true);

    private void ToggleLocalVadClick(object sender, RoutedEventArgs e) =>
        V2SetLocalVadTrim(Options.LocalVadOption.IsChecked == true);

    private void V2ContextModeClick(object sender, RoutedEventArgs e)
    {
        if (sender is RadioButton rb && rb.Tag is string tag && Enum.TryParse<ContextLevel>(tag, out var level))
            V2SetContextMode(level);
    }

    private void V2RetentionClick(object sender, RoutedEventArgs e)
    {
        if (sender is RadioButton rb && rb.Tag is string tag && Enum.TryParse<HistoryRetention>(tag, out var ret))
            V2SetHistoryRetention(ret);
    }

    private void V2RefreshUiClick(object sender, RoutedEventArgs e) => SyncV2ReferenceControls();

    private void V2HistorySearchChanged(object sender, TextChangedEventArgs e) => SyncV2ReferenceControls();

    private void V2CopySelectedHistoryClick(object sender, RoutedEventArgs e)
    {
        if (Options.V2HistoryList.SelectedItem is V2HistoryRow row)
        {
            Clipboard.SetText(row.FinalText);
            Notify("已复制所选历史成稿");
        }
    }

    private void V2DeleteSelectedHistoryClick(object sender, RoutedEventArgs e)
    {
        if (Options.V2HistoryList.SelectedItem is V2HistoryRow row)
            V2DeleteHistory(row.ResultId);
    }

    private void V2ClearHistoryClick(object sender, RoutedEventArgs e) => V2ClearHistory(false);

    private void V2AddTermClick(object sender, RoutedEventArgs e)
    {
        string text = Options.V2NewTermBox.Text.Trim();
        if (text.Length == 0) return;
        try
        {
            V2AddManualTerm(text);
            Options.V2NewTermBox.Clear();
            Notify($"已添加词条：{text}");
        }
        catch (Exception ex) { Notify(ex.Message); }
    }

    private void V2RememberClick(object sender, RoutedEventArgs e) => RememberFocusedSelection(allowClipboardFallback: true);
    private void V2UndoRememberClick(object sender, RoutedEventArgs e) => V2UndoLastRemember();

    private void V2PinTermClick(object sender, RoutedEventArgs e)
    {
        if (Options.V2LexiconList.SelectedItem is V2TermRow row) V2ToggleTermPin(row.TermId);
    }

    private void V2ToggleTermClick(object sender, RoutedEventArgs e)
    {
        if (Options.V2LexiconList.SelectedItem is V2TermRow row) V2ToggleTermStatus(row.TermId);
    }

    private void V2DeleteTermClick(object sender, RoutedEventArgs e)
    {
        if (Options.V2LexiconList.SelectedItem is V2TermRow row) V2DeleteTerm(row.TermId);
    }

    private void V2MineHabitsClick(object sender, RoutedEventArgs e)
    {
        V2RefreshStyleFromHistory();
        Notify("已根据本机历史更新风格习惯分析");
    }

    private void V2LockHabitClick(object sender, RoutedEventArgs e)
    {
        if (Options.V2HabitsList.SelectedItem is LearnedHabitItem item) V2ToggleLockHabit(item.Id);
    }

    private void V2ForgetHabitClick(object sender, RoutedEventArgs e)
    {
        if (Options.V2HabitsList.SelectedItem is LearnedHabitItem item) V2ForgetHabit(item.Id);
    }

    private void V2ResetHabitsClick(object sender, RoutedEventArgs e) => V2ResetStyleLearning();

    private void V2CopyInboxClick(object sender, RoutedEventArgs e)
    {
        if (Options.V2InboxList.SelectedItem is V2InboxRow row)
        {
            Clipboard.SetText(row.FinalText);
            Notify("已复制待取箱成稿");
        }
    }

    private sealed record V2HistoryRow(Guid ResultId, string FinalText, string Display);
    private sealed record V2TermRow(Guid TermId, string Display);
    private sealed record V2InboxRow(Guid ResultId, string FinalText, string Display);

    private void SyncV2ReferenceControls()
    {
        if (OptionsHost.Child == null) return;
        Options.GlobalSelectionPillOption.IsChecked = _prefs.GlobalSelectionPill;
        Options.AutoStyleOption.IsChecked = _prefs.AutoStyleLearning;
        Options.LocalVadOption.IsChecked = _prefs.LocalVadTrim;
        Options.CursorContextL2Option.IsChecked = _prefs.EnableCursorContextL2;

        string shortcut = string.IsNullOrWhiteSpace(_prefs.RememberShortcut) ? "Ctrl+Alt+Shift+R" : _prefs.RememberShortcut;
        Options.V2KeyCtrlAltShiftR.IsChecked = shortcut.Equals("Ctrl+Alt+Shift+R", StringComparison.OrdinalIgnoreCase);
        Options.V2KeyAltR.IsChecked = shortcut.Equals("Alt+R", StringComparison.OrdinalIgnoreCase);
        Options.V2KeyCtrlAltK.IsChecked = shortcut.Equals("Ctrl+Alt+K", StringComparison.OrdinalIgnoreCase);

        var level = CurrentContextLevel();
        Options.V2CtxSmart.IsChecked = level == ContextLevel.TermsAndSessionBody;
        Options.V2CtxTerms.IsChecked = level == ContextLevel.TermsOnly;
        Options.V2CtxOff.IsChecked = level == ContextLevel.Off;

        var ret = CurrentHistoryRetention();
        Options.V2Ret30.IsChecked = ret == HistoryRetention.Days30;
        Options.V2RetForever.IsChecked = ret == HistoryRetention.Forever;
        Options.V2RetOff.IsChecked = ret == HistoryRetention.Off;

        var state = V2GetStateSnapshot();
        Options.V2StatusSummary.Text =
            $"活跃会话槽：{state.ActiveContextSlots}/32 · 历史：{state.HistoryCount} 条 · 启用词：{state.ActiveTermCount} 个 · 已学习惯：{state.LearnedHabitCount} 项";
        Options.V2UndoRememberBtn.IsEnabled = state.CanUndoRemember;
        Options.V2EnableMigratedBtn.Visibility = state.MigratedLocalOnlyCount > 0 ? Visibility.Visible : Visibility.Collapsed;
        Options.V2EnableMigratedBtn.Content = $"一键启用 {state.MigratedLocalOnlyCount} 个旧词参与云端";

        string q = Options.V2HistorySearch.Text;
        var page = V2SearchHistory(q, 0, 30);
        Options.V2HistoryList.ItemsSource = page.Items
            .Select(h => new V2HistoryRow(
                h.ResultId,
                h.ObservedUpdate ?? h.FinalText,
                $"[{h.CreatedUtc.ToLocalTime():MM-dd HH:mm}] ({h.AppName}) {h.FinalText}" +
                (h.ObservedUpdate != null ? $"  → 改：{h.ObservedUpdate}" : "")))
            .ToArray();

        var lex = V2GetLexiconSnapshot();
        Options.V2LexiconList.ItemsSource = lex.Terms
            .OrderByDescending(t => t.Pinned)
            .ThenByDescending(t => t.LastConfirmedUtc)
            .Select(t => new V2TermRow(
                t.TermId,
                $"{(t.Pinned ? "★ " : "")}{t.Written}  [{t.Source}/{t.Status}/{t.Scope}{(t.LocalOnly ? "/仅本机" : "")}]"))
            .ToArray();

        Options.V2HabitsList.ItemsSource = V2ListLearnedHabits();

        Options.V2InboxList.ItemsSource = V2GetResultInbox()
            .Select(r => new V2InboxRow(r.ResultId, r.FinalText, $"[{r.CreatedUtc.ToLocalTime():HH:mm:ss}] ({r.AppName}/{r.Disposition}) {r.FinalText}"))
            .ToArray();

        Options.V2DiagnosticsList.ItemsSource = V2GetDiagnostics()
            .Reverse()
            .Take(12)
            .Select(d => $"[{d.TimestampUtc.ToLocalTime():HH:mm:ss}] {d.Choice}/{d.Result} · 总{d.ElapsedMs}ms (ASR尾{d.AsrTailMs}ms / 润色{d.EditMs}ms) · 词{d.TermCount}/文{d.ContextRecords} · {string.Join(",", d.Reasons)}")
            .ToArray();
    }

    private QuickRememberMenu? _quickRememberMenu;

    public void V2IgnoreTerm(string word)
    {
        if (string.IsNullOrWhiteSpace(word)) return;
        _v2Lexicon.IgnoreTerm(word, DateTimeOffset.UtcNow);
        Notify($"已忽略词条：{word.Trim()}");
        Overlay.ShowNotice($"已忽略：{word.Trim()}", 2000);
        SyncV2EnginePrefs();
    }

    public RememberReceipt? V2RememberSelection(TermScope? forceScope = null, bool alwaysReplace = false)
    {
        var focused = InputTarget.DictationWatch.TryReadFocusedSelection(allowClipboardFallback: true);
        if (focused == null) return null;
        return ApplyRememberSelection(focused, forceScope, alwaysReplace);
    }

    public void V2ShowQuickRememberMenu() => RememberFocusedSelection(allowClipboardFallback: true);

    private void RememberFocusedSelection(bool allowClipboardFallback = true)
    {
        var focused = InputTarget.DictationWatch.TryReadFocusedSelection(allowClipboardFallback);
        if (focused == null)
        {
            Notify("请先在可编辑框中选中要记住的词");
            Overlay.ShowNotice("请先选中要记住的词", 2000);
            return;
        }

        string app = focused.ProcessName ?? "";
        string? alignedOld = TryResolveAlignedOldWord(focused, app, out _, out _);
        ShowQuickRememberMenuFor(focused, alignedOld, app);
    }

    private void ShowQuickRememberMenuFor(InputTarget.DictationWatch.FocusedSelectionInfo focused, string? alignedOld, string app)
    {
        _rememberPill?.Close();
        _quickRememberMenu?.Close();
        var menu = new QuickRememberMenu(
            focused.Selected,
            alignedOld,
            app,
            canUndo: _lastRememberReceipt != null,
            screenBounds: focused.ScreenBounds,
            onPick: choice =>
            {
                switch (choice)
                {
                    case QuickRememberChoice.RememberGlobal:
                        ApplyRememberSelection(focused, forceScope: TermScope.Global, alwaysReplace: false);
                        break;
                    case QuickRememberChoice.RememberAppOnly:
                        ApplyRememberSelection(focused, forceScope: TermScope.App, alwaysReplace: false);
                        break;
                    case QuickRememberChoice.AlwaysReplace:
                        ApplyRememberSelection(focused, forceScope: null, alwaysReplace: true);
                        break;
                    case QuickRememberChoice.IgnoreWord:
                        V2IgnoreTerm(focused.Selected);
                        break;
                    case QuickRememberChoice.UndoLast:
                        V2UndoLastRemember();
                        break;
                }
            });
        _quickRememberMenu = menu;
        menu.Closed += (_, _) => { if (_quickRememberMenu == menu) _quickRememberMenu = null; };
        menu.Show();
        menu.Activate();
    }

    private string? TryResolveAlignedOldWord(
        InputTarget.DictationWatch.FocusedSelectionInfo focused,
        string app,
        out Guid? relResultId,
        out string? origInserted)
    {
        relResultId = null;
        origInserted = null;
        var now = DateTimeOffset.UtcNow;
        if (_lastExternalDelivery is { } last &&
            now - last.DeliveredUtc <= TimeSpan.FromSeconds(45) &&
            last.AppName.Equals(app, StringComparison.OrdinalIgnoreCase))
        {
            relResultId = last.ResultId;
            origInserted = last.FinalText;
            if (!string.IsNullOrEmpty(focused.ObservedText) && focused.SelectionStart is >= 0)
            {
                string? aligned = UnifiedLexicon.AlignOldWordByPosition(
                    origInserted, focused.ObservedText, focused.Selected, focused.SelectionStart.Value);
                if (aligned != null && PhoneticMatcher.CanBindExplicitRelation(aligned, focused.Selected))
                    return aligned;
            }
        }
        return null;
    }

    private RememberReceipt? ApplyRememberSelection(
        InputTarget.DictationWatch.FocusedSelectionInfo focused,
        TermScope? forceScope,
        bool alwaysReplace)
    {
        string app = focused.ProcessName ?? "";
        var now = DateTimeOffset.UtcNow;
        string? alignedOld = TryResolveAlignedOldWord(focused, app, out var relResultId, out var origInserted);

        if (alwaysReplace && !string.IsNullOrEmpty(alignedOld))
        {
            var scope = forceScope ?? (string.IsNullOrWhiteSpace(app) ? TermScope.Global : TermScope.App);
            string scopeKey = scope == TermScope.Global ? "" : app;
            var receipt = _v2Lexicon.RememberInScope(focused.Selected, alignedOld, scope, scopeKey, alwaysReplace: true, now);
            if (receipt == null) { Notify("该内容无法加入词典"); return null; }
            _lastRememberReceipt = receipt;
            string scopeTag = scope == TermScope.Global ? "所有应用" : $"仅 {app}";
            string autoMsg = $"已设为自动纠正（{scopeTag}）：{receipt.Heard} → {receipt.Written}";
            Notify(autoMsg);
            Overlay.ShowDone(autoMsg, 2400);
            SyncV2EnginePrefs();
            return receipt;
        }

        if (forceScope is TermScope.Global or TermScope.App)
        {
            string scopeKey = forceScope == TermScope.App ? app : "";
            var menuReceipt = _v2Lexicon.RememberInScope(focused.Selected, alignedOld, forceScope.Value, scopeKey, alwaysReplace: false, now);
            if (menuReceipt == null) { Notify("该内容无法加入词典"); return null; }
            _lastRememberReceipt = menuReceipt;
            string scopeLabel = forceScope == TermScope.App && !string.IsNullOrWhiteSpace(app) ? $"仅 {app}" : "所有应用";
            string msg = alignedOld != null
                ? $"已记住（{scopeLabel}）：{alignedOld} → {menuReceipt.Written}"
                : $"已记住（{scopeLabel}）：{menuReceipt.Written}";
            Notify(msg);
            Overlay.ShowDone(msg, 2400);
            SyncV2EnginePrefs();
            return menuReceipt;
        }

        var defaultReceipt = _v2Lexicon.RememberExplicit(
            selectedWord: focused.Selected,
            resultId: relResultId,
            originalInsertedText: origInserted,
            currentObservedText: focused.ObservedText,
            selectionStartInObserved: focused.SelectionStart,
            appName: app,
            projectName: null,
            nowUtc: now);

        if (defaultReceipt == null)
        {
            Notify("该内容无法加入词典");
            return null;
        }

        _lastRememberReceipt = defaultReceipt;
        var savedTerm = _v2Lexicon.Snapshot().Terms.FirstOrDefault(t => t.TermId == defaultReceipt.TermId);
        string defaultScope = savedTerm?.Scope == TermScope.Global ? "所有应用"
            : !string.IsNullOrWhiteSpace(savedTerm?.ScopeKey) ? $"仅 {savedTerm.ScopeKey}" : "当前应用";
        string defaultMsg = defaultReceipt.Heard != null
            ? $"已记住（{defaultScope}）：{defaultReceipt.Heard} → {defaultReceipt.Written}"
            : $"已记住（{defaultScope}）：{defaultReceipt.Written}";
        Notify(defaultMsg);
        Overlay.ShowDone(defaultMsg, 2400);
        SyncV2EnginePrefs();
        return defaultReceipt;
    }

    private void RecordV2Outcome(
        Guid sessionId,
        Guid resultId,
        WindowContextInfo windowCtx,
        string? conversationId,
        string rawText,
        string baseText,
        string finalText,
        TextChoice choice,
        DeliveryDisposition disposition,
        string[] reasons,
        long elapsedMs,
        long audioMs,
        long asrTailMs,
        long editMs,
        int termCount,
        int contextCount)
    {
        var now = DateTimeOffset.UtcNow;
        var record = new ResultRecord(resultId, sessionId, now, windowCtx.AppName, rawText, baseText, finalText, choice, disposition, reasons);
        _v2Inbox.Add(record, now);

        if (!string.IsNullOrWhiteSpace(finalText) &&
            disposition is not (DeliveryDisposition.Blocked or DeliveryDisposition.Cancelled or DeliveryDisposition.Failed))
        {
            var entry = new Keyless.Core.V2.HistoryEntry(
                resultId, sessionId, now, windowCtx.AppName, windowCtx.WindowTitle, conversationId,
                rawText, finalText, null, choice, disposition, SessionKey: windowCtx.SessionKey);
            _v2History.Record(entry, now);
            // Only active sessions with >=1 completed dictation enter the 32-slot LRU context pool.
            // Own window ("Keyless") stays isolated and never evicts/resets external app slots.
            if (!windowCtx.AppName.Equals("Keyless", StringComparison.OrdinalIgnoreCase))
                _v2Context.RecordCompletedTurn(windowCtx, entry, now, InputTarget.DictationTarget.IsWindowAlive);
            if (_prefs.AutoStyleLearning && _useDevice)
                _v2StyleMiner.RefreshFromHistory(_v2History, now, _v2Lexicon);
        }

        _v2Diagnostics.Record(new DiagnosticsRecord(
            sessionId, "Ended", elapsedMs, audioMs, asrTailMs, editMs,
            termCount, contextCount, choice, disposition, reasons, now));

        if (OptionsHost.Child != null) Dispatcher.InvokeAsync(SyncV2ReferenceControls);
        V2StateChanged?.Invoke();
    }

    private async Task WatchExternalEditV2Async(
        InputTarget.DictationWatch watch,
        Guid resultId,
        WindowContextInfo windowCtx,
        string rawText,
        string deliveredText,
        Guid[] appliedRelationIds,
        AppContextInfo legacyContext)
    {
        int expectedGen = _v2History.ClearGeneration;
        _lastExternalDelivery = (resultId, windowCtx.AppName, rawText, deliveredText, expectedGen, DateTimeOffset.UtcNow);
        using var pending = _watch = new CancellationTokenSource();
        try
        {
            await watch.WatchAsync(deliveredText, final =>
            {
                if (pending.IsCancellationRequested || _exiting || _watch != pending) return;
                if (final == deliveredText) return;
                var now = DateTimeOffset.UtcNow;
                bool learned = _v2Lexicon.ObserveExternalEdit(
                    resultId, rawText, deliveredText, final, windowCtx.AppName, windowCtx.ProjectName, now, appliedRelationIds);
                _v2History.TryAttachObservedUpdate(resultId, expectedGen, final, hasDisputedEdit: !learned);
                if (_prefs.AutoStyleLearning)
                    _v2StyleMiner.RefreshFromHistory(_v2History, now, _v2Lexicon);
                if (learned)
                {
                    Dispatcher.InvokeAsync(() =>
                    {
                        if (!_exiting)
                        {
                            Notify("已自动记住本次纠错");
                            SyncV2ReferenceControls();
                        }
                    });
                }
                else
                {
                    Dispatcher.InvokeAsync(() => { if (!_exiting) SyncV2ReferenceControls(); });
                }
                V2StateChanged?.Invoke();
            }, pending.Token);
        }
        catch (Exception) { /* Accessibility glitches never disturb dictation or typing. */ }
        finally { if (_watch == pending) _watch = null; }
    }
}
