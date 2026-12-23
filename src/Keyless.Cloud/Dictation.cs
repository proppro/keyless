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
    private sealed class Session(bool held, InputTarget.DictationTarget? target, TextBox? inAppTarget)
    {
        internal IAudioInput? Input { get; set; }
        internal bool Held { get; } = held;
        internal InputTarget.DictationTarget? Target { get; } = target;
        internal TextBox? InAppTarget { get; } = inAppTarget;
        internal CancellationTokenSource Cancel { get; } = new();
        internal Stopwatch Clock { get; } = new();
        internal Stopwatch Opening { get; } = Stopwatch.StartNew();
        internal Stopwatch Stopped { get; } = new();
        internal int DisplaySecond { get; set; } = -1;
        internal string DisplayTime { get; set; } = "";
        internal bool Editing { get; set; }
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
            Notify("请先连接千问语音");
            ShowSetup();
        }
        else _ = BeginAsync(false);
    }

    private void CancelClick(object sender, RoutedEventArgs e) => End(true);

    private TextBox? FocusedInAppTextBox()
    {
        if (Keyboard.FocusedElement is TextBox tb && tb != Workspace && tb.IsVisible && tb.IsEnabled && !tb.IsReadOnly)
            return tb;
        return null;
    }

    internal OverlayWindow? RecordingOverlay => _overlay;
    internal bool RecordingCapsuleVisible => _overlay?.IsVisible == true && _overlay.FinishButton.IsVisible;

    internal bool CaptureReady => _run?.Input != null;

    // WaveIn construction and driver startup may block. The UI must still paint and process key-up.
    private async Task<IAudioInput> OpenCaptureAsync(CancellationToken token)
    {
        var open = Task.Run(() =>
        {
            token.ThrowIfCancellationRequested();
            var input = _input();
            try
            {
                token.ThrowIfCancellationRequested();
                input.Start();
                return input;
            }
            catch { input.Dispose(); throw; }
        }, token);
        try { return await open.WaitAsync(token); }
        catch (OperationCanceledException)
        {
            // A cancelled driver call may finish after the UI has returned to idle.
            _ = DisposeLateCaptureAsync(open);
            throw;
        }
    }

    private static async Task DisposeLateCaptureAsync(Task<IAudioInput> open)
    {
        try { (await open.ConfigureAwait(false)).Dispose(); }
        catch (Exception) { /* Failed/cancelled opens own their cleanup. */ }
    }

    private void BeginDisplay(nint targetWindow)
    {
        Notify("");
        ModeList.IsOpen = false;
        TopNav.IsEnabled = Modes.IsEnabled = StatusBadge.IsEnabled = false;
        _hotkeys?.SetCancel(true);
        Overlay.ApplyAppearance(_prefs.Capsule, _prefs.CapsuleTone);
        Overlay.Begin("准备中", targetWindow);
        Overlay.LiveDot.Opacity = 0.35;
        _timer.Start();
    }

    internal void End(bool cancel)
    {
        if (_run is not { } run) return;
        if (cancel || run.Input == null) run.Cancel.Cancel();
        if (run.Input == null)
        {
            if (!_exiting) Overlay.Dismiss();
            return;
        }
        if (run.Stopped.IsRunning) return;
        run.Clock.Stop();
        run.Stopped.Start();
        run.Input.Stop();
        if (_exiting) return;
        Overlay.ShowProcessing();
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
        if (run.Stopped.IsRunning) return;
        if (run.Clock.Elapsed.TotalSeconds >= DictationTiming.RecordingSeconds) { End(false); return; }
        var elapsed = run.Clock.Elapsed;
        if ((int)elapsed.TotalSeconds != run.DisplaySecond)
        {
            run.DisplaySecond = (int)elapsed.TotalSeconds;
            run.DisplayTime = elapsed.ToString(@"mm\:ss");
        }
        Overlay.UpdateLevel(run.Input.Level, run.DisplayTime);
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

    private static bool InsertIntoInAppTextBox(TextBox box, string text)
    {
        if (!box.IsVisible || !box.IsEnabled || box.IsReadOnly) return false;
        string current = box.Text ?? "";
        int start = Math.Clamp(box.SelectionStart, 0, current.Length);
        int length = Math.Clamp(box.SelectionLength, 0, current.Length - start);
        string insert = box.AcceptsReturn ? text : text.ReplaceLineEndings(" ").Trim();
        if (box.MaxLength > 0)
        {
            int available = Math.Max(0, box.MaxLength - (current.Length - length));
            if (insert.Length > available) insert = insert[..available];
        }
        box.Text = current[..start] + insert + current[(start + length)..];
        box.CaretIndex = start + insert.Length;
        box.Focus();
        return true;
    }

    internal async Task BeginAsync(bool held, bool continuous = false, bool command = false, TextBox? forceInApp = null)
    {
        if (Busy || _speech is not { } api) return;
        if (command && (_ai == null || !_prefs.VoiceCommands)) return;
        StopTest();
        _watch?.Cancel();
        var window = forceInApp != null ? 0 : (held || continuous ? InputTarget.GetForegroundWindow() : 0);
        bool external = forceInApp == null && (held || continuous) && window != 0 && !InputTarget.IsOwnWindow(window);
        if (!external && _activePage is "Settings" or "PlanAccount" or "Capsule" or "Stats") return;
        var inAppTarget = forceInApp ?? (!external && (held || continuous) ? FocusedInAppTextBox() : null);
        bool hidden = false;
        void ShowWorkspace()
        {
            if (!hidden || _exiting) return;
            hidden = false;
            bool activate = ShowActivated;
            try
            {
                // Return a previously open window without taking focus from the recipient.
                ShowActivated = false;
                Show();
            }
            finally { ShowActivated = activate; }
        }
        int characters = 0;
        using var target = external ? new InputTarget.DictationTarget(window, InputTrace) : null;
        void Feedback(string message)
        {
            if (_exiting) return;
            Notify(message);
            if (external || inAppTarget != null) Overlay.ShowNotice(message, 3500);
        }
        try
        {
            var session = _run = new Session(held, target, inAppTarget);
            var token = session.Cancel.Token;
            BeginDisplay(external ? window : 0);
            string overlayLabel = command ? "语音指令" : continuous ? "连续听写" : "";
            if (!held && !continuous && forceInApp == null && IsVisible && WindowState != WindowState.Minimized)
            {
                hidden = true;
                Hide();
            }
            var capture = session.Input = await OpenCaptureAsync(token);
            token.ThrowIfCancellationRequested();
            session.Clock.Start();
            Overlay.SetReady(overlayLabel);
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
            var speechOptions = new Preferences
            {
                SharedNames = _prefs.SharedNames,
                SessionWeights = correctNames ? _vocabulary.SpeechWeights(context, DateTimeOffset.UtcNow) : null
            };
            var style = _prefs.Mode == DictationMode.Original ? WritingStyle.Verbatim : WritingStyle.Natural;
            var raw = await Task.Run(() => api.TranscribeAsync(Frames(capture, token),
                speechOptions, style, _ => { }, token), token);
            token.ThrowIfCancellationRequested();
            if (_exiting) return;
            session.Clock.Stop();
            if (string.IsNullOrWhiteSpace(raw)) { Feedback("没听清，请重试"); return; }

            var scene = adaptive ? context.Scene : Preferences.SceneFor(process);
            _scene = scene;
            var writer = _writing ??= new Writing(_prefs.Words, technicalTerms: true);
            var notes = _ai?.Memory.Notes ?? [];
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
                _ai?.Memory.Apply(names.Text, scene, options, writer) ?? options.FinalizeDictation(writer, names.Text, scene);
            var local = AutomaticWriting.Apply(draft, _prefs);
            string text = selected ?? local;
            bool structured = _prefs.Mode == DictationMode.Structured && _prefs.SplitParagraphs;
            string? alert = null;
            bool edit = _ai != null && !command && _prefs.Mode != DictationMode.Original && !local.Contains('\n') &&
                PersonalAI.ShouldCorrect(local) && (_prefs.SimplifySpeech || structured);
            var remaining = TimeSpan.FromSeconds(8) - session.Stopped.Elapsed;
            if (_ai != null && (command || edit && remaining > TimeSpan.Zero) && target?.Moved != true)
            {
                session.Editing = true;
                using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
                deadline.CancelAfter(command ? TimeSpan.FromSeconds(40) :
                    TimeSpan.FromMilliseconds(Math.Min(5000, remaining.TotalMilliseconds)));
                try
                {
                    var action = command ? EditTask.Command : structured ? EditTask.Format : EditTask.Correct;
                    var spellings = command ? [] : names.ProtectedNames(local, rules);
                    string result = (await _ai.EditAsync(selected ?? local, scene, action, deadline.Token, command ? raw : null,
                        adaptive ? context.Preference : "", spellings, names.Review)).Trim();
                    deadline.Token.ThrowIfCancellationRequested();
                    if (command) text = result;
                    else if (names.Accept(local, result, structured, spellings))
                        text = _ai.Memory.Ending(result, scene, _prefs);
                    else alert = "改动较大，已采用本地整理";
                }
                catch (Exception ex) when (!token.IsCancellationRequested)
                {
                    alert = command ? PlanException.Explain(ex) : "ChatGPT 暂不可用，已采用本地整理";
                }
            }
            else if (command) alert = "已保留原稿，请检查账户或焦点";
            token.ThrowIfCancellationRequested();
            if (_exiting) return;

            int count = command || !_prefs.CollectStats ? 0 : DictationStats.CountCharacters(text);
            // In-app editable TextBox (e.g. 对话训练 ChatInput / 词库记忆 / Editor) writes directly at the caret
            if (inAppTarget != null)
            {
                ShowWorkspace();
                if (InsertIntoInAppTextBox(inAppTarget, text))
                {
                    characters = count;
                    if (alert != null) Overlay.ShowNotice(alert, 2800);
                    else Overlay.ShowDone("已输入", 900);
                    return;
                }
                Display(text);
                characters = count;
                _revert = selected ?? draft;
                Overlay.ShowNotice("焦点已切换，文字留在听写页", 3000);
                return;
            }

            bool CanInsert() => session.Stopped.IsRunning && DictationTiming.CanInsert(session.Stopped.Elapsed);
            var delivery = command || target == null || !_prefs.InsertAtCursor ? DeliveryResult.Preview
                : !CanInsert() ? DeliveryResult.ManualOnly
                : await target.TryInsertAsync(text, _prefs.UsePaste, token, CanInsert);
            if (_exiting) return;
            target?.Trace($"outcome={delivery}, moved={target.Movement}, left={target.LeftWindow}, stopped={session.Stopped.ElapsedMilliseconds}ms");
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
            Display(text);
            characters = count;
            _revert = selected ?? draft;
            if (alert != null) Notify(alert);
            if (!external) return;
            if (delivery == DeliveryResult.Preview && target?.Moved != true)
            {
                SelectPage("Dictate");
                Restore();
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
            _run = null;
            if (run != null)
            {
                run.Cancel.Dispose();
                try { run.Input?.Dispose(); }
                catch (Exception) { Feedback("麦克风未正常关闭，请重启"); }
            }
            _control.Reset();
            if (!_exiting)
            {
                if (!external && inAppTarget == null) _overlay?.Dismiss();
                ShowWorkspace();
                Idle();
                if (characters > 0 && run != null)
                {
                    _statistics.Record(DateOnly.FromDateTime(DateTime.Now), characters, run.Clock.Elapsed);
                    if (_activePage == "Stats") ShowStatistics();
                }
            }
        }
    }
}
