using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Media;
using System.Windows.Threading;
using Keyless.App.Audio;
using Keyless.App.Native;
using Keyless.Core;

namespace Keyless.App;

public partial class CloudWindow
{
    private sealed class Session(IAudioInput input, bool held, InputTarget.DictationTarget? target)
    {
        internal IAudioInput Input { get; } = input;
        internal bool Held { get; } = held;
        internal InputTarget.DictationTarget? Target { get; } = target;
        internal CancellationTokenSource Cancel { get; } = new();
        internal Stopwatch Clock { get; } = Stopwatch.StartNew();
        internal Stopwatch Stopped { get; } = new();
        internal bool Editing { get; set; }
        internal string? Fault { get; set; }
    }

    internal Action<string>? InputTrace { get; set; }
    private Session? _run;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(40) };

    private void Listen(object sender, RoutedEventArgs e)
    {
        if (_run != null) End(_run.Stopped.IsRunning);
        else if (_speech == null) ShowSetup();
        else _ = BeginAsync(false);
    }

    private void CancelClick(object sender, RoutedEventArgs e) => End(true);

    private void BeginDisplay(bool external)
    {
        Notify("");
        _overlay?.Dismiss();
        Result.Visibility = MicIcon.Visibility = HoldHint.Visibility = Setup.Visibility = Visibility.Collapsed;
        Home.Visibility = StopIcon.Visibility = Status.Visibility = Cancel.Visibility = Visibility.Visible;
        Status.Text = "正在听…";
        Mic.Background = new SolidColorBrush(Color.FromRgb(229, 65, 79));
        Mic.ToolTip = "结束听写";
        AutomationProperties.SetName(Mic, "结束听写");
        Settings.IsEnabled = false;
        _hotkeys?.SetCancel(true);
        Cancel.Content = _hotkeys?.CanCancel == true ? "取消   Esc" : "取消";
        if (external) Overlay.Begin();
        _timer.Start();
    }

    internal void End(bool cancel)
    {
        if (_run is not { } run) return;
        if (cancel) run.Cancel.Cancel();
        if (run.Stopped.IsRunning) return;
        run.Stopped.Start();
        run.Input.Stop();
        if (_exiting) return;
        Status.Text = cancel ? "已取消" : "正在识别…";
        Mic.Background = (Brush)FindResource("ButtonFill");
        Mic.ToolTip = "取消";
        AutomationProperties.SetName(Mic, "取消");
        StopIcon.Visibility = Visibility.Collapsed;
        BusyIcon.Visibility = Visibility.Visible;
        if (run.Target != null) Overlay.ShowProcessing();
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
            // Stop capture on a real app switch. Finish already spoken audio for manual recovery.
            End(false);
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
        if (run.Target != null) Overlay.UpdateLevel(run.Input.Level, run.Clock.Elapsed.ToString(@"mm\:ss"));
        if (IsVisible && WindowState != WindowState.Minimized) Signal.Update(run.Input.Level);
    }

    // Buffer only until the input control is verified and the Qwen session is ready.
    // Changes to the editor revoke delivery, never discard an in-flight transcript.
    private static async IAsyncEnumerable<float[]> Frames(Session run,
        [EnumeratorCancellation] CancellationToken token)
    {
        await foreach (var frame in run.Input.Read(token).WithCancellation(token).ConfigureAwait(false))
        {
            token.ThrowIfCancellationRequested();
            yield return frame;
        }
        token.ThrowIfCancellationRequested();
    }

    private async Task PasteOnceAsync(InputTarget.DictationTarget original, string text)
    {
        if (Busy || !_hasResult || text != Editor.Text) return;
        _modal = true;
        long start = Environment.TickCount64;
        try
        {
            var result = await original.PasteOnRequestAsync(text, () =>
                !_exiting && _hasResult && Editor.Text == text && Environment.TickCount64 - start < 3000);
            if (!_exiting && result != DeliveryResult.Inserted) Overlay.OfferCopy("请手动输入");
        }
        catch (Exception) { if (!_exiting) Overlay.OfferCopy("请手动输入"); }
        finally { _modal = false; }
    }

    internal async Task BeginAsync(bool held, bool continuous = false, bool command = false)
    {
        if (Busy || Setup.IsVisible || _speech is not { } api || Settings.ContextMenu.IsOpen) return;
        if (command && (_ai == null || !_prefs.VoiceCommands)) return;
        var window = held || continuous ? InputTarget.GetForegroundWindow() : 0;
        bool external = (held || continuous) && !InputTarget.IsOwnWindow(window);
        using var target = external ? new InputTarget.DictationTarget(window, InputTrace) : null;
        void Feedback(string message)
        {
            if (_exiting) return;
            Notify(message);
            if (external) Overlay.ShowNotice(message, 3500);
        }
        try
        {
            var session = _run = new Session(_input(), held, target);
            var token = session.Cancel.Token;
            // Buffer startup frames until the password check has completed.
            session.Input.Start();
            BeginDisplay(external);
            if (external && (continuous || command)) Overlay.Begin(command ? "语音指令" : "连续听写");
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
                selected = target != null ? await target.CommandSelectionAsync(token) : Editor.SelectedText;
                if (string.IsNullOrWhiteSpace(selected)) { Feedback("请先在可编辑框中选中文字"); return; }
            }
            void Partial(string part) => Dispatcher.InvokeAsync(() =>
            {
                if (_run == session && !session.Stopped.IsRunning)
                    Status.Text = part.Length > 22 ? "…" + part[^22..] : part;
            });
            // No aliases, local dictionary or conversations are passed to the recognition service.
            var speechOptions = new Preferences { SharedNames = _prefs.SharedNames };
            var style = _prefs.Mode == DictationMode.Original ? WritingStyle.Verbatim : WritingStyle.Natural;
            var raw = await Task.Run(() => api.TranscribeAsync(Frames(session, token),
                speechOptions, style, Partial, token), token);
            token.ThrowIfCancellationRequested();
            if (_exiting) return;
            if (string.IsNullOrWhiteSpace(raw)) { Feedback("没听清，请重试"); return; }

            var scene = external ? Preferences.SceneFor(InputTarget.ApplicationName(window)) : Scene.General;
            _scene = scene;
            var writer = _writing ??= new Writing(_prefs.Words, technicalTerms: true);
            var draft = _prefs.Mode == DictationMode.Original ? raw :
                _ai?.Memory.Apply(raw, scene, _prefs, writer) ?? _prefs.FinalizeDictation(writer, raw, scene);
            string text = selected ?? draft;
            bool structured = _prefs.Mode == DictationMode.Structured;
            bool review = command || structured;
            string? alert = null;
            if (_ai != null && (review || _prefs.Mode == DictationMode.Smart && PersonalAI.ShouldCorrect(draft))
                && target?.Moved != true)
            {
                session.Editing = true;
                Status.Text = "正在使用 ChatGPT 订阅…";
                using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
                deadline.CancelAfter(review ? TimeSpan.FromSeconds(40) : TimeSpan.FromSeconds(5));
                try
                {
                    var action = command ? EditTask.Command : structured ? EditTask.Format : EditTask.Correct;
                    string result = await _ai.EditAsync(selected ?? draft, scene, action, deadline.Token, command ? raw : null);
                    deadline.Token.ThrowIfCancellationRequested();
                    if (review) text = result;
                    else if (PersonalAI.SafeToInsert(draft, result)) text = _ai.Memory.Ending(result, scene, _prefs);
                    else alert = "改动较大，已保留原稿";
                }
                catch (Exception ex) when (!token.IsCancellationRequested)
                {
                    alert = ex is OperationCanceledException ? "GPT 超时，已保留原稿" : PlanException.Explain(ex);
                }
            }
            else if (review) alert = "已保留原稿，请检查账户或焦点";
            token.ThrowIfCancellationRequested();
            if (_exiting) return;
            bool CanInsert() => session.Stopped.IsRunning && DictationTiming.CanInsert(session.Stopped.Elapsed);
            var delivery = review || target == null || !_prefs.InsertAtCursor ? DeliveryResult.Preview
                : !CanInsert() ? DeliveryResult.ManualOnly
                : await target.TryInsertAsync(text, _prefs.UsePaste, token, CanInsert);
            if (_exiting) return;
            target?.Trace($"outcome={delivery}, moved={target.Movement}, left={target.LeftWindow}, stopped={session.Stopped.ElapsedMilliseconds}ms");
            if (delivery == DeliveryResult.Inserted)
            {
                // Never retry a successful keyboard batch or store an automatic history.
                if (alert != null) Overlay.ShowNotice(alert, 2800);
                else Overlay.Dismiss();
                return;
            }

            token.ThrowIfCancellationRequested();
            Display(text);
            _revert = selected ?? draft;
            if (alert != null) Notify(alert);
            if (!external) return;
            if (target?.Moved == true) Overlay.OfferCopy("焦点已切换");
            else if (delivery == DeliveryResult.Preview) Restore();
            else if (delivery == DeliveryResult.Incomplete) Overlay.ShowNotice("可能只输入了一部分，点击核对", 6500);
            else if (delivery == DeliveryResult.CannotVerify && !_prefs.UsePaste && target?.Opaque == true)
                Overlay.OfferCopy("自定义输入框", () => PasteOnceAsync(target, text));
            else Overlay.OfferCopy(delivery switch
            {
                DeliveryResult.FocusChanged => "焦点已切换",
                DeliveryResult.CannotVerify => "已保留文字",
                _ => "未自动输入"
            });
        }
        catch (OperationCanceledException) { Feedback(_run?.Fault ?? "已取消"); }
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
                try { run.Input.Dispose(); }
                catch (Exception) { Feedback("麦克风未正常关闭，请重启"); }
            }
            _control.Reset();
            if (!_exiting) Idle();
        }
    }
}
