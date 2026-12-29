using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using Keyless.App.Audio;
using Keyless.App.Native;
using Keyless.Core;

namespace Keyless.App;

public partial class CloudWindow
{
    // A provider may retain its callback after completion. Keep it separate from the
    // session so a late result cannot hold on to the input control or the window.
    private sealed class PreviewBuffer
    {
        private readonly Lock _gate = new();
        private string? _pending;
        private bool _closed;

        internal void Publish(string text)
        {
            lock (_gate) if (!_closed) _pending = text;
        }

        internal string? Take(bool close = false)
        {
            lock (_gate)
            {
                if (close) _closed = true;
                var snapshot = _pending;
                _pending = null;
                return snapshot;
            }
        }
    }

    private sealed class Session(bool held, InputTarget.DictationTarget? target, TextBox? inAppTarget)
    {
        internal IAudioInput? Input { get; set; }
        internal bool Held { get; } = held;
        internal bool Trial { get; init; }
        internal InputTarget.DictationTarget? Target { get; } = target;
        internal TextBox? InAppTarget { get; } = inAppTarget;
        internal CancellationTokenSource Cancel { get; } = new();
        internal Stopwatch Clock { get; } = new();
        internal Stopwatch Opening { get; } = Stopwatch.StartNew();
        internal Stopwatch Stopped { get; } = new();
        internal int DisplaySecond { get; set; } = -1;
        internal string DisplayTime { get; set; } = "";
        internal bool SlowDevice { get; set; }
        internal bool Editing { get; set; }
        internal PreviewBuffer Previews { get; } = new();
        internal bool Live;
        internal Task Writing { get; set; } = Task.CompletedTask;
        internal TextBoxStream? Local { get; set; }
        internal string? Fault { get; set; }
    }

    internal Action<string>? InputTrace { get; set; }
    private Session? _run;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(40) };

    private void Listen(object sender, RoutedEventArgs e)
    {
        if (_run != null) End(_run.Stopped.IsRunning);
        else if (_speech == null)
        {
            OpenSettings("Doubao");
        }
        else _ = BeginAsync(false);
    }

    private void CancelClick(object sender, RoutedEventArgs e) => End(true);

    private TextBox? FocusedInAppTextBox()
    {
        if (Keyboard.FocusedElement is TextBox tb && (ModelPicker.Child == null || tb != Models.Workspace) && tb.IsVisible && tb.IsEnabled && !tb.IsReadOnly)
            return tb;
        return null;
    }

    internal OverlayWindow? RecordingOverlay => _overlay;
    internal bool RecordingCapsuleVisible => _overlay?.IsVisible == true && _overlay.FinishButton.IsVisible;

    internal bool CaptureReady => _run?.Input != null;

    private Task<IAudioInput?>? _prepared;
    internal bool DevicePrepared => _prepared?.IsCompletedSuccessfully == true && _prepared.Result != null;
    private Task<IAudioInput>? _pending;

    internal void PrepareCapture(Func<IAudioInput>? factory = null)
    {
        if (factory == null && (!_shell || !_useDevice)) return;
        if (_exiting || _speech == null || !_prefs.PrepareInput || _prepared != null || _pending != null || _run != null) return;
        string device = _prefs.Device;
        _prepared = Task.Run<IAudioInput?>(() =>
        {
            try { return factory?.Invoke() ?? new PreparedInput(device); }
            catch { return null; } // Driver may not support pre-opening. Fall back on demand.
        });
    }

    private void ReleasePrepared()
    {
        CancelPending();
        if (_prepared is { } task)
        {
            _prepared = null;
            _ = Task.Run(async () => TryRelease(await task));
        }
    }

    private Task<IAudioInput> StartCapture()
    {
        var prepared = _prepared;
        _prepared = null;
        return Task.Run(async () =>
        {
            var input = prepared == null ? null : await prepared;
            if (input != null)
            {
                try { input.Start(); return input; }
                catch { TryRelease(input); }
            }
            input = _input();
            try { input.Start(); return input; }
            catch { TryRelease(input); throw; }
        });
    }

    // Keep the initial frames locally during gesture disambiguation. Only a confirmed
    // gesture with an eligible target reaches TranscribeAsync.
    internal void StartPending()
    {
        if (Busy || _testInput != null || InSettings || _speech == null || _pending != null || !DevicePrepared) return;
        _pending = StartCapture();
    }

    internal void CancelPending()
    {
        if (_pending is not { } pending) return;
        _pending = null;
        _ = Task.Run(() => DisposeLateCaptureAsync(pending));
        PrepareCapture();
    }

    // WaveIn construction and driver startup may block. The UI must still paint and process key-up.
    private async Task<IAudioInput> OpenCaptureAsync(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var open = _pending ?? StartCapture();
        _pending = null;
        try { return await open.WaitAsync(token); }
        catch (OperationCanceledException)
        {
            // A cancelled driver call may finish after the UI has returned to idle.
            _ = DisposeLateCaptureAsync(open);
            throw;
        }
    }

    private static bool TryRelease(IAudioInput? input)
    {
        try { input?.Dispose(); return true; }
        catch (Exception) { return false; }
    }

    private static async Task DisposeLateCaptureAsync(Task<IAudioInput> open)
    {
        try { (await open.ConfigureAwait(false)).Dispose(); }
        catch (Exception) { /* Failed/cancelled opens own their cleanup. */ }
    }

    private void BeginDisplay(Session run, nint targetWindow)
    {
        Notify("");
        SetPool(false, false);
        Routes.IsEnabled = TopNav.IsEnabled = StatusBadge.IsEnabled = false;
        _hotkeys?.SetCancel(true);
        _timer.Start();
        if (run.Trial)
        {
            _overlay?.Dismiss();
            ShortcutHint.Visibility = Visibility.Hidden;
            DraftHint.Visibility = Visibility.Collapsed;
            HomeTitle.Text = "正在听…";
            TrialStatus.Text = "正在准备麦克风…";
            TrialTime.Text = "00:00";
            TrialMeter.Configure(CapsuleStyle.Porcelain01, _prefs.Theme == AppTheme.Dark ? CapsuleColor.Black : CapsuleColor.White);
            TrialMeter.Reset();
            TrialBar.Visibility = Visibility.Visible;
            DraftControls.Visibility = Visibility.Collapsed;
            Editor.IsReadOnly = true;
            TrialStop.IsEnabled = false;
            Mic.ToolTip = "结束试说";
            AutomationProperties.SetName(Mic, "结束试说");
            return;
        }
        Overlay.ApplyAppearance(_prefs.Capsule, _prefs.CapsuleTone);
        Overlay.Begin("", targetWindow);
        Overlay.LiveDot.Opacity = 0.35;
    }

    internal void End(bool cancel)
    {
        if (_run is not { } run) return;
        if (cancel || run.Input == null) run.Cancel.Cancel();
        if (run.Input == null)
        {
            if (!_exiting && !run.Trial) Overlay.Dismiss();
            return;
        }
        if (run.Stopped.IsRunning) return;
        run.Clock.Stop();
        run.Stopped.Start();
        try { run.Input.Stop(); }
        catch (Exception)
        {
            run.Fault = "麦克风未能正常结束，请重试";
            run.Cancel.Cancel();
            return;
        }
        if (_exiting) return;
        if (run.Trial)
        {
            TrialStatus.Text = "正在整理…";
            TrialStop.IsEnabled = false;
            TrialMeter.Reset();
        }
        else Overlay.ShowProcessing();
    }

    private void Tick(object? sender, EventArgs e)
    {
        if (_run is not { } run || run.Cancel.IsCancellationRequested) return;
        run.Target?.ObserveFocus();
        if (run.Target?.Protected == true)
        {
            run.Fault = "密码框已保护，已停止听写";
            End(true);
            return;
        }
        if (run.Target?.LeftWindow == true && !run.Stopped.IsRunning)
        {
            End(false);
            return;
        }
        if (run.Input == null)
        {
            if (run.Opening.ElapsedMilliseconds > 650 && !run.SlowDevice && !run.Trial)
            {
                run.SlowDevice = true;
                Overlay.SetReady("等待麦克风");
            }
            if (run.Opening.Elapsed.TotalSeconds > 8) { run.Fault = "麦克风启动超时"; End(true); }
            return;
        }
        if (run.Editing) return;
        if (run.Stopped.IsRunning)
        {
            if (run.Stopped.Elapsed.TotalSeconds > 12) run.Fault = "识别超时，请重试";
            else if (!run.Input.CaptureEnded && run.Stopped.Elapsed.TotalSeconds > 5) run.Fault = "麦克风未能正常结束";
        }
        else if (Environment.TickCount64 - run.Input.LastFrameTicks > 4000) run.Fault = "未收到声音，请检查麦克风";
        if (run.Fault != null) { End(true); return; }
        // Coalesce interim Partial snapshots for in-app TextBoxStream only.
        // External dictation keeps the floating capsule strictly minimalist (waveform only, no live captions).
        if (run.Previews.Take() is { } snapshot && run.Local != null)
            run.Live |= run.Local.Update(snapshot);
        if (run.Stopped.IsRunning) return;
        if (run.Clock.Elapsed.TotalSeconds >= DictationTiming.RecordingSeconds) { End(false); return; }
        var elapsed = run.Clock.Elapsed;
        if ((int)elapsed.TotalSeconds != run.DisplaySecond)
        {
            run.DisplaySecond = (int)elapsed.TotalSeconds;
            run.DisplayTime = elapsed.ToString(@"mm\:ss");
        }
        if (run.Trial)
        {
            TrialTime.Text = run.DisplayTime;
            TrialMeter.Push(run.Input.Level);
        }
        else Overlay.UpdateLevel(run.Input.Level, run.DisplayTime);
    }

    private static async IAsyncEnumerable<float[]> Frames(IAudioInput input,
        [EnumeratorCancellation] CancellationToken token)
    {
        await foreach (var frame in input.Read(token).WithCancellation(token).ConfigureAwait(false))
        {
            token.ThrowIfCancellationRequested();
            yield return frame;
        }
        token.ThrowIfCancellationRequested();
    }

    // Trial replaces the draft. Dictation in another Keyless box owns just the
    // original selection. Never splice a later snapshot into a user's new edit.
    private sealed class TextBoxStream(TextBox box, bool trial)
    {
        private readonly string _original = box.Text;
        private readonly int _start = box.SelectionStart, _length = box.SelectionLength;
        private string _last = box.Text;
        private int _caret = box.SelectionStart, _selection = box.SelectionLength;
        private bool _changed, _committed;

        internal bool Update(string text, bool final = false)
        {
            if (box.Text != _last || !trial && (!box.IsVisible || !box.IsEnabled || box.IsReadOnly ||
                box.SelectionStart != _caret || box.SelectionLength != _selection)) return false;
            int start = trial ? 0 : _start, length = trial ? _original.Length : _length;
            string insert = box.AcceptsReturn ? text : text.ReplaceLineEndings(" ").Trim();
            if (box.MaxLength > 0)
            {
                int available = Math.Max(0, box.MaxLength - (_original.Length - length));
                if (insert.Length > available)
                {
                    if (available > 0 && char.IsHighSurrogate(insert[available - 1])) available--;
                    insert = insert[..available];
                }
            }
            var next = _original[..start] + insert + _original[(start + length)..];
            if (_last != next)
            {
                box.Text = next;
                box.Select(start + insert.Length, 0);
                _last = box.Text;
                _caret = box.SelectionStart;
                _selection = box.SelectionLength;
                _changed = true;
                if (trial) box.ScrollToEnd();
            }
            _committed = final;
            return true;
        }

        internal void Rollback()
        {
            if (!_changed || _committed || box.Text != _last) return;
            box.Text = _original;
            box.Select(_start, _length);
        }
    }

    internal async Task BeginAsync(bool held, bool continuous = false, bool command = false, TextBox? forceInApp = null)
    {
        if (Busy || _speech is not { } api)
        {
            if (_run is { Editing: true } && (held || continuous) && !_exiting)
            {
                Notify("上句还在整理中，本次未录音");
                Overlay.ShowNotice("上句还在整理，未录音", 1500);
            }
            return;
        }
        var editorAI = EditorAI; // Freeze the route for this utterance.
        if (command && (editorAI == null || !_prefs.VoiceCommands)) return;
        StopTest();
        _watch?.Cancel();
        var sessionId = Guid.NewGuid();
        var resultId = Guid.NewGuid();
        var totalWatch = Stopwatch.StartNew();
        var window = forceInApp != null ? 0 : (held || continuous ? InputTarget.GetForegroundWindow() : 0);
        bool external = forceInApp == null && (held || continuous) && window != 0 && !InputTarget.IsOwnWindow(window);
        if (!external && (_activePage is "Stats" or "Personal" || InSettings)) { CancelPending(); return; }
        var inAppTarget = forceInApp ?? (!external && (held || continuous) ? FocusedInAppTextBox() : null);
        int characters = 0;
        bool showDraft = false;
        using var target = external ? new InputTarget.DictationTarget(window, InputTrace) : null;
        void Feedback(string message)
        {
            if (_exiting) return;
            Notify(message);
            if (external || inAppTarget != null) Overlay.ShowNotice(message, 3500);
        }
        try
        {
            var session = _run = new Session(held, target, inAppTarget) { Trial = !held && !continuous && forceInApp == null };
            var token = session.Cancel.Token;
            var opening = OpenCaptureAsync(token);
            if (session.Trial || inAppTarget != null)
                session.Local = new TextBoxStream(inAppTarget ?? Editor, session.Trial);
            try { BeginDisplay(session, external ? window : 0); }
            catch { session.Cancel.Cancel(); _ = DisposeLateCaptureAsync(opening); throw; }
            string overlayLabel = command ? "语音指令" : continuous ? "免提听写" : "";
            var capture = session.Input = await opening;
            token.ThrowIfCancellationRequested();
            session.Clock.Start();
            if (session.Trial)
            {
                TrialStatus.Text = "正在听";
                TrialStop.IsEnabled = true;
            }
            else Overlay.SetReady(overlayLabel);
            if (target != null && !await target.CanStartOnlineAsync(token))
            {
                token.ThrowIfCancellationRequested();
                Feedback(target.Protected ? "密码框已保护，未发送音频" : "无法检查窗口，请在主界面试说");
                return;
            }
            token.ThrowIfCancellationRequested();
            var contextLevel = CurrentContextLevel();
            // Capture L2 read-only cursor prefix right at recording start while target window is verified focused,
            // and strictly only when master ContextMode is NOT Off.
            string? capturedCursorPrefix = contextLevel != Keyless.Core.V2.ContextLevel.Off &&
                _prefs.EnableCursorContextL2 && target != null && _useDevice
                ? InputTarget.DictationWatch.TryReadCursorPrefix(window, 120)
                : null;
            string? selected = null;
            if (command)
            {
                selected = target != null
                    ? await target.CommandSelectionAsync(token)
                    : (inAppTarget?.SelectedText ?? Editor.SelectedText);
                if (string.IsNullOrWhiteSpace(selected)) { Feedback("请先在可编辑框中选中文字"); return; }
            }
            var process = external ? InputTarget.ApplicationName(window) : "Keyless";
            var windowTitle = target?.WindowTitle ?? "Keyless";
            var windowCtx = Keyless.Core.V2.WindowContextExtractor.Analyze(
                process, windowTitle, target?.WindowHandle ?? 0,
                explicitConversationId: external ? null : "keyless-main-draft");
            var context = AppContextInfo.For(process);
            var now = DateTimeOffset.UtcNow;

            // v2.2: 32-slot LRU multi-session context pool + cold history backfill + L1 window terms + S/A/C mined terms
            var resolvedContext = _v2Context.ResolveForWindow(
                contextLevel,
                windowCtx, _v2Lexicon, _v2History,
                termCapacity: 100, now, _useDevice ? _v2StyleMiner : null);

            // Always enable hotword sync for both Qwen and Doubao (no manual toggle required).
            // For real speech APIs include L1 window-title & consensus terms; keep synthetic probe hotwords strictly lexicon-only
            IEnumerable<string> asrTerms = _useDevice
                ? resolvedContext.StandardTerms
                : _v2Lexicon.SelectForCloud(windowCtx.AppName, windowCtx.ProjectName, 100, now).StandardTerms;
            string[] sharedHotwords = asrTerms
                .Concat(_prefs.SharedNames)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Take(100)
                .ToArray();
            var speechOptions = new Preferences
            {
                TechnicalTerms = _prefs.TechnicalTerms,
                Language = _prefs.Language,
                SharedNames = sharedHotwords,
                SessionWeights = _vocabulary.SpeechWeights(context, now)
            };
            // Unified v2 automatic pipeline: always capture natural speech with native smoothing & hotwords.
            // One-off verbatim output is triggered cleanly by speaking "保留原话", and raw text stays viewable in history.
            const WritingStyle style = WritingStyle.Natural;
            // Publish interim partials for in-app TextBoxStream only (external capsule stays minimalist waveform)
            Action<string> preview = !command ? session.Previews.Publish : static _ => { };
            Keyless.Core.V2.LocalVad.StreamFilter? vad = _prefs.LocalVadTrim && _useDevice
                ? new Keyless.Core.V2.LocalVad.StreamFilter()
                : null;
            var audioStream = vad != null ? vad.FilterAsync(Frames(capture, token), token) : Frames(capture, token);
            var raw = await Task.Run(() => api.TranscribeAsync(audioStream,
                speechOptions, style, preview, token), token);
            var pending = session.Previews.Take(close: true);
            await session.Writing;
            token.ThrowIfCancellationRequested();
            if (_exiting) return;
            session.Clock.Stop();
            long asrTailMs = session.Stopped.ElapsedMilliseconds;
            if (vad != null && !vad.HasSpeech) { Feedback("未检测到人声，已拦截空录"); return; }
            if (string.IsNullOrWhiteSpace(raw)) { Feedback("没听清，请重试"); return; }

            var scene = windowCtx.LegacyScene;
            _scene = scene;
            var writer = _writing ??= new Writing(_prefs.Words, technicalTerms: true);

            // R -> S -> B -> C -> F via Keyless v2 zero-click automatic 6-scene pipeline
            var matchedHints = _v2Lexicon.MatchedHintsFor(raw, windowCtx.AppName, windowCtx.ProjectName, resolvedContext.BodySnippets);
            var editPlan = Keyless.Core.V2.SpokenDirectiveParser.Parse(raw, hasUnresolvedCandidateTerm: matchedHints.Any(h => !h.LocalOnly));
            var (alwaysReplaced, appliedRelationIds) = _v2Lexicon.ApplyAlwaysReplace(editPlan.ContentText, windowCtx.AppName, windowCtx.ProjectName);
            var autoPrefs = _prefs.Mode == DictationMode.Original ? _prefs with { Mode = DictationMode.Smart } : _prefs;
            var localDraft = autoPrefs.FinalizeDictation(writer, alwaysReplaced, scene);
            var localBase = editPlan.Action == Keyless.Core.V2.SpokenAction.KeepVerbatim
                ? editPlan.ContentText
                : AutomaticWriting.Apply(localDraft, autoPrefs);

            string text = selected ?? localBase;
            bool onlineApplied = false;
            string? alert = null;
            var choice = Keyless.Core.V2.TextChoice.Base;
            string[] v2Reasons = editPlan.Reasons;
            long editMs = 0;

            if (command && editorAI != null && target?.Moved != true)
            {
                session.Editing = true;
                var editWatch = Stopwatch.StartNew();
                using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
                deadline.CancelAfter(TimeSpan.FromSeconds(30));
                try
                {
                    text = (await editorAI.EditAsync(selected!, scene, EditTask.Command, deadline.Token, raw)).Trim();
                    onlineApplied = true;
                    choice = Keyless.Core.V2.TextChoice.Manual;
                }
                catch (Exception ex) when (!token.IsCancellationRequested)
                {
                    alert = EditFailure(ex);
                }
                editMs = editWatch.ElapsedMilliseconds;
            }
            else if (!command)
            {
                session.Editing = true;
                var editWatch = Stopwatch.StartNew();
                int remainingMs = (int)Math.Max(0, Keyless.Core.V2.SessionCoordinator.PolishCeilingMs - session.Stopped.ElapsedMilliseconds);
                bool aiEnabled = _prefs.SimplifySpeech && editorAI != null;
                var (styleHint, preserveIdioms) = _prefs.AutoStyleLearning
                    ? _v2StyleMiner.BuildPromptGuidance(windowCtx.ToneScene)
                    : (null, []);
                var sceneStyle = _v2StyleMiner.GetProfile(windowCtx.ToneScene);
                bool omitPeriod = _prefs.OmitDictationPeriod
                    || (_prefs.OmitChatPeriod && scene == Scene.Chat)
                    || (windowCtx.ToneScene == Keyless.Core.V2.ToneScene.ShortSearch)
                    || (_prefs.AutoStyleLearning && sceneStyle.PreferOmitPeriod == true);
                var outcome = await Keyless.Core.V2.TextPipelineV2.RunAsync(
                    new Keyless.Core.V2.PolishRequest(
                        RawText: raw,
                        Plan: editPlan,
                        BaseText: localBase,
                        Scene: scene,
                        StandardTerms: resolvedContext.StandardTerms,
                        MatchedLocalHints: matchedHints,
                        RecentContextSnippets: resolvedContext.BodySnippets,
                        OmitEndingPeriod: omitPeriod,
                        ToneScene: windowCtx.ToneScene,
                        IsFarSessionReference: resolvedContext.IsFarSessionReference,
                        StyleHint: styleHint,
                        PreserveIdioms: preserveIdioms,
                        CursorPrefix: capturedCursorPrefix),
                    llm: editorAI?.Plan,
                    aiPolishEnabled: aiEnabled,
                    remainingBudgetMs: remainingMs,
                    ct: token);
                editMs = editWatch.ElapsedMilliseconds;
                text = outcome.FinalText;
                choice = outcome.Choice;
                v2Reasons = outcome.Reasons;
                onlineApplied = outcome.Choice == Keyless.Core.V2.TextChoice.Polished;
                if (v2Reasons.Contains("COUNT_MISMATCH")) alert = $"只听到 {editPlan.ActualCount} 项，已按实际内容排版";
                else if (v2Reasons.Contains("POLISH_TIMEOUT")) alert = $"整理超时（{editMs / 1000.0:0.0}s），已采用本地快稿";
                else if (v2Reasons.Contains("POLISH_FAILED")) alert = "整理请求失败，已采用本地快稿";
                else if (v2Reasons.Contains("FACT_CHANGED") || v2Reasons.Contains("CONTENT_TRUNCATED") || v2Reasons.Contains("CONTENT_EXPANDED") || v2Reasons.Contains("CHATTY_PREAMBLE"))
                    alert = "已保护原意并采用安全稿";
            }

            token.ThrowIfCancellationRequested();
            if (_exiting) return;

            int words = _prefs.CollectStats ? DictationStats.CountCharacters(text) : 0;
            int count = command ? 0 : words;
            if (_prefs.CollectStats)
            {
                var mode = command ? "指令" : choice == Keyless.Core.V2.TextChoice.Raw ? "口述原话"
                    : onlineApplied ? EditorName
                    : v2Reasons.Contains("POLISH_TIMEOUT") ? "超时退回本地"
                    : v2Reasons.Contains("POLISH_FAILED") ? "失败退回本地"
                    : v2Reasons.Contains("FACT_CHANGED") ? "原意保护退回本地"
                    : v2Reasons.Contains("FAST_PATH_SKIP") ? "极速直出" : "本地整理";
                string timingNote = editMs > 0
                    ? $"ASR收尾 {asrTailMs / 1000.0:0.0}s + {mode} {editMs / 1000.0:0.0}s"
                    : $"ASR收尾 {asrTailMs / 1000.0:0.0}s · {mode}";
                LastRun.Text = $"上次  {words} 字   ·   {session.Clock.Elapsed.TotalSeconds:0.#} 秒   ·   {mode}";
                LastRun.ToolTip = $"{PoolAsrName.Text} → {mode}  ·  {timingNote}" + (alert == null ? "" : "  ·  " + alert);
                LastRun.Visibility = Visibility.Visible;
            }

            // In-app editable TextBox writes directly at the caret
            if (inAppTarget != null)
            {
                if (session.Local!.Update(text, final: true))
                {
                    characters = count;
                    RecordV2Outcome(sessionId, resultId, windowCtx, "keyless-main-draft",
                        raw, localBase, text, choice, Keyless.Core.V2.DeliveryDisposition.AppApplied, v2Reasons,
                        totalWatch.ElapsedMilliseconds, (long)session.Clock.Elapsed.TotalMilliseconds,
                        asrTailMs, editMs, resolvedContext.StandardTerms.Length, resolvedContext.BodySnippets.Length);
                    if (alert != null) Overlay.ShowNotice(alert, 2400);
                    else Overlay.ShowDone("已输入", 900);
                    return;
                }
                if (inAppTarget != Editor)
                {
                    Display(text);
                    characters = count;
                    _revert = selected ?? localDraft;
                }
                Overlay.ShowNotice(inAppTarget == Editor ? "文稿已变动，已停止写入" : "焦点已切换，文字留在听写页", 3000);
                return;
            }

            bool CanInsert() => session.Stopped.IsRunning && DictationTiming.CanInsert(session.Stopped.Elapsed);
            var delivery = target == null ? DeliveryResult.Preview
                : !CanInsert() ? DeliveryResult.ManualOnly
                : command && onlineApplied && !string.IsNullOrEmpty(selected)
                    ? await target.TryReplaceCommandSelectionAsync(selected, text, token, CanInsert)
                : command ? DeliveryResult.Preview
                : await target.TryInsertAsync(text, _prefs.UsePaste, token, CanInsert);
            if (_exiting) return;
            target?.Trace($"outcome={delivery}, moved={target.Movement}, left={target.LeftWindow}, stopped={session.Stopped.ElapsedMilliseconds}ms");

            var v2Disp = delivery switch
            {
                DeliveryResult.Inserted => Keyless.Core.V2.DeliveryDisposition.Confirmed,
                DeliveryResult.Incomplete => Keyless.Core.V2.DeliveryDisposition.Uncertain,
                DeliveryResult.Blocked => Keyless.Core.V2.DeliveryDisposition.Blocked,
                _ => Keyless.Core.V2.DeliveryDisposition.Preview
            };
            RecordV2Outcome(sessionId, resultId, windowCtx, external ? null : "keyless-main-draft",
                raw, localBase, text, choice, v2Disp, v2Reasons,
                totalWatch.ElapsedMilliseconds, (long)session.Clock.Elapsed.TotalMilliseconds,
                asrTailMs, editMs, resolvedContext.StandardTerms.Length, resolvedContext.BodySnippets.Length);

            if (_prefs.CollectStats && external && delivery != DeliveryResult.Inserted) LastRun.Text = $"上次  {count} 字   ·   已留在文稿";
            if (delivery == DeliveryResult.Inserted)
            {
                characters = count;
                if (!command && !session.Cancel.IsCancellationRequested &&
                    target?.Watch is { } watch && DictationChange.Eligible(text))
                {
                    _ = WatchExternalEditV2Async(watch, resultId, windowCtx, raw, text, appliedRelationIds, context);
                }
                if (alert != null) Overlay.ShowNotice(alert, 2400);
                else Overlay.ShowDone(command ? "已改写 · Ctrl+Z 撤销" : "已输入", command ? 1400 : 800);
                return;
            }

            token.ThrowIfCancellationRequested();
            if (session.Trial) session.Local!.Update(text, final: true);
            Display(text);
            characters = count;
            _revert = selected ?? localDraft;
            if (alert != null) Notify(alert);
            if (!external) return;
            if (delivery == DeliveryResult.Preview && target?.Moved != true)
            {
                showDraft = true;
            }
            else Overlay.ShowNotice(delivery switch
            {
                DeliveryResult.FocusChanged => "焦点已切换，文字留在 Keyless",
                DeliveryResult.Incomplete => "可能只输入了部分文字，点击核对",
                DeliveryResult.ModifiersHeld => "组合键未松开，文字留在 Keyless",
                _ => "未能写入，点击查看听写稿"
            }, 3500);
        }
        catch (OperationCanceledException) { Feedback(_run?.Fault ?? "已取消"); }
        catch (MissingMicrophoneException ex) { Feedback(ex.Message); }
        catch (OnlineSpeechException ex) { Feedback(ex.Message); }
        catch (Exception) { Feedback("听写中断，请检查麦克风和网络"); }
        finally
        {
            _timer.Stop();
            _hotkeys?.SetCancel(false);
            var run = _run;
            if (run != null)
            {
                run.Previews.Take(close: true);
                try { await run.Writing; }
                catch (OperationCanceledException) { }
                catch (Exception) { Feedback("实时写入中断，请核对输入框"); }
                try
                {
                    run.Local?.Rollback();
                    if (target != null) await target.RollbackAsync();
                }
                catch (Exception) { Feedback("未能撤回临时文字，请核对输入框"); }
                run.Cancel.Dispose();
                if (run.Input is PreparedInput ready) _ = Task.Run(() => TryRelease(ready));
                else if (!TryRelease(run.Input)) Feedback("麦克风未正常关闭，请重试");
            }
            _run = null;
            _control.NotifySessionEnded();
            if (!_exiting)
            {
                if (run?.Trial == true)
                {
                    ShortcutHint.Visibility = Visibility.Visible;
                    DraftHint.Visibility = Editor.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
                    TrialBar.Visibility = Visibility.Collapsed;
                    DraftControls.Visibility = Visibility.Visible;
                    Editor.IsReadOnly = false;
                }
                else if (!external && inAppTarget == null) _overlay?.Dismiss();
                if (showDraft) { SelectPage("Dictate"); Restore(); }
                Idle();
                if (characters > 0 && run != null)
                {
                    _statistics.Record(DateOnly.FromDateTime(DateTime.Now), characters, run.Clock.Elapsed);
                    RefreshPool();
                    if (_activePage == "Stats") ShowStatistics();
                    if (_activePage == "Personal") RefreshPersonalSummary();
                }
            }
        }
    }
}
