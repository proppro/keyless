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
        ModeList.IsOpen = false;
        SetPool(false, false);
        Routes.IsEnabled = TopNav.IsEnabled = Modes.IsEnabled = StatusBadge.IsEnabled = false;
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
        // Coalesce snapshots while a slow accessibility provider is busy.
        if (run.Writing.IsCompleted && run.Previews.Take() is { } snapshot)
        {
            if (run.Local != null) run.Live |= run.Local.Update(snapshot);
            else if (run.Target != null)
                run.Writing = run.Target.PreviewAsync(snapshot, _prefs.UsePaste, run.Cancel.Token);
        }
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
        if (Busy || _speech is not { } api) return;
        var editorAI = EditorAI; // Freeze the route for this utterance.
        if (command && (editorAI == null || !_prefs.VoiceCommands)) return;
        StopTest();
        _watch?.Cancel();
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
            string overlayLabel = command ? "语音指令" : continuous ? "连续听写" : "";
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
            string? selected = null;
            if (command)
            {
                selected = target != null
                    ? await target.CommandSelectionAsync(token)
                    : (inAppTarget?.SelectedText ?? Editor.SelectedText);
                if (string.IsNullOrWhiteSpace(selected)) { Feedback("请先在可编辑框中选中文字"); return; }
            }
            var process = external ? InputTarget.ApplicationName(window) : "";
            var context = AppContextInfo.For(process);
            bool adaptive = external && !command && _vocabulary.Enabled && _prefs.Mode != DictationMode.Original;
            bool correctNames = !command && _prefs.Mode != DictationMode.Original;
            bool approved = api is not DoubaoSpeech || _providers.SeedHotwords;
            var speechOptions = new Preferences
            {
                TechnicalTerms = _prefs.TechnicalTerms,
                Language = _prefs.Language,
                SharedNames = approved ? _prefs.SharedNames : [],
                SessionWeights = correctNames && approved ? _vocabulary.SpeechWeights(context, DateTimeOffset.UtcNow) : null
            };
            var style = _prefs.Mode == DictationMode.Original ? WritingStyle.Verbatim : WritingStyle.Natural;
            bool stream = !command && (session.Local != null || target != null && _prefs.InsertAtCursor);
            if (stream) target?.StartStreaming(held && _prefs.CloudKey == DictationKey.RightControl);
            Action<string> preview = stream ? session.Previews.Publish : static _ => { };
            var raw = await Task.Run(() => api.TranscribeAsync(Frames(capture, token),
                speechOptions, style, preview, token), token);
            var pending = session.Previews.Take(close: true);
            await session.Writing;
            token.ThrowIfCancellationRequested();
            if (_exiting) return;
            session.Clock.Stop();
            if (string.IsNullOrWhiteSpace(raw)) { Feedback("没听清，请重试"); return; }

            var scene = adaptive ? context.Scene : Preferences.SceneFor(process);
            _scene = scene;
            var writer = _writing ??= new Writing(_prefs.Words, technicalTerms: true);
            var notes = _seedEditor == null ? _ai?.Memory.Notes ?? [] : [];
            var now = DateTimeOffset.UtcNow;
            var names = correctNames ? _vocabulary.ResolveNames(context, raw, now, _prefs.Words, notes)
                : new NameCorrection(raw, [], null);
            var rules = adaptive ? _vocabulary.Rules(context, names.Text, now, _prefs.Words, notes) : [];
            var options = _prefs;
            if (rules.Length > 0)
            {
                options = _prefs with { Words = _prefs.Words.Concat(rules).Take(Writing.MaxRules).ToArray() };
                writer = new Writing(options.Words, technicalTerms: true);
            }
            var draft = _prefs.Mode == DictationMode.Original ? raw :
                editorAI?.Memory.Apply(names.Text, scene, options, writer) ?? options.FinalizeDictation(writer, names.Text, scene);
            // A final snapshot can arrive between the last 40 ms tick and end of audio.
            bool live = session.Live || target?.HasPreview == true;
            if (pending != null && session.Local != null) session.Local.Update(pending);
            var local = AutomaticWriting.Apply(draft, _prefs);
            string text = selected ?? local;
            bool structured = _prefs.SplitParagraphs && (_prefs.Mode == DictationMode.Structured ||
                _prefs.Mode == DictationMode.Smart && (local.Length >= 78 || local.Contains('\n')));
            bool onlineApplied = false;
            string? alert = null;
            bool edit = editorAI != null && !command && _prefs.Mode != DictationMode.Original &&
                PersonalAI.ShouldCorrect(local) && (_prefs.SimplifySpeech || structured);
            if (stream && edit && target is { Moved: false } && pending != null && !target.HasPreview &&
                session.Stopped.Elapsed < TimeSpan.FromSeconds(3))
                await target.PreviewAsync(pending, _prefs.UsePaste, token);
            var remaining = TimeSpan.FromSeconds(8) - session.Stopped.Elapsed;
            if (editorAI != null && (command || edit && remaining > TimeSpan.Zero) && target?.Moved != true)
            {
                session.Editing = true;
                using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
                deadline.CancelAfter(command ? TimeSpan.FromSeconds(40) :
                    TimeSpan.FromMilliseconds(Math.Min(structured ? 7800 : 5000, remaining.TotalMilliseconds)));
                try
                {
                    var action = command ? EditTask.Command : structured ? EditTask.Format : EditTask.Correct;
                    var spellings = command ? [] : names.ProtectedNames(local, rules);
                    string result = (await editorAI.EditAsync(selected ?? local, scene, action, deadline.Token, command ? raw : null,
                        adaptive && _seedEditor == null ? context.Preference : "", spellings, _seedEditor == null ? names.Review : null)).Trim();
                    deadline.Token.ThrowIfCancellationRequested();
                    if (command) { text = result; onlineApplied = true; }
                    else if (names.Accept(local, result, structured, spellings))
                    {
                        var formatted = AutomaticWriting.Apply(editorAI.Memory.Ending(result, scene, _prefs), _prefs);
                        if (!local.Contains('\n') || formatted.Contains('\n'))
                        {
                            text = formatted;
                            onlineApplied = true;
                        }
                        else alert = "已保留原有分段";
                    }
                    else alert = "改动较大，已采用本地整理";
                }
                catch (Exception ex) when (!token.IsCancellationRequested)
                {
                    alert = command ? EditFailure(ex) : "在线整理暂不可用，已采用本地排版";
                }
            }
            else if (command) alert = "已保留原稿，请检查账户或焦点";
            token.ThrowIfCancellationRequested();
            if (_exiting) return;

            int words = _prefs.CollectStats ? DictationStats.CountCharacters(text) : 0;
            int count = command ? 0 : words;
            if (_prefs.CollectStats)
            {
                var mode = command ? "指令" : _prefs.Mode == DictationMode.Original ? "原文"
                    : onlineApplied ? EditorName : alert != null ? "本地回退" : "基础排版";
                var status = live ? "实时写入" : !stream ? "预览" : "结束写入";
                LastRun.Text = $"上次  {words} 字   ·   {session.Clock.Elapsed.TotalSeconds:0.#} 秒   ·   {status}   ·   {mode}";
                LastRun.ToolTip = $"{PoolAsrName.Text} → {mode}  ·  {status}" +
                    (!live && stream && target != null ? "  ·  " + target.StreamStatus : "") +
                    (alert == null ? "" : "  ·  " + alert);
                LastRun.Visibility = Visibility.Visible;
            }
            // In-app editable TextBox (e.g. 对话训练 ChatInput / 词库记忆 / Editor) writes directly at the caret
            if (inAppTarget != null)
            {
                if (session.Local!.Update(text, final: true))
                {
                    characters = count;
                    if (alert != null) Overlay.ShowNotice(alert, 2800);
                    else Overlay.ShowDone("已输入", 900);
                    return;
                }
                if (inAppTarget != Editor)
                {
                    Display(text);
                    characters = count;
                    _revert = selected ?? draft;
                }
                Overlay.ShowNotice(inAppTarget == Editor ? "文稿已变动，已停止写入" : "焦点已切换，文字留在听写页", 3000);
                return;
            }

            bool CanInsert() => session.Stopped.IsRunning && DictationTiming.CanInsert(session.Stopped.Elapsed);
            var delivery = command || target == null || !_prefs.InsertAtCursor ? DeliveryResult.Preview
                : !CanInsert() ? DeliveryResult.ManualOnly
                : await target.TryInsertAsync(text, _prefs.UsePaste, token, CanInsert);
            if (_exiting) return;
            target?.Trace($"outcome={delivery}, moved={target.Movement}, left={target.LeftWindow}, stopped={session.Stopped.ElapsedMilliseconds}ms");
            if (_prefs.CollectStats && external && delivery != DeliveryResult.Inserted) LastRun.Text = $"上次  {count} 字   ·   已留在文稿";
            if (delivery == DeliveryResult.Inserted)
            {
                characters = count;
                if (adaptive && context.CanLearn && !session.Cancel.IsCancellationRequested &&
                    target?.Watch is { } watch && DictationChange.Eligible(raw))
                    _ = WatchInsertion(watch, context, text);
                if (alert != null) Overlay.ShowNotice(alert, 2800);
                else Overlay.Dismiss();
                return;
            }

            token.ThrowIfCancellationRequested();
            if (session.Trial) session.Local!.Update(text, final: true);
            Display(text);
            characters = count;
            _revert = selected ?? draft;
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
                _ => "未能输入，点击查看听写稿"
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
            _control.Reset();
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
