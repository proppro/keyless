using System.Diagnostics;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Media;
using System.Windows.Threading;
using Keyless.App.Audio;
using Keyless.App.Native;
using Keyless.Core;

namespace Keyless.App;

public partial class MainWindow
{
    private sealed class Session(IAudioInput input, bool overlay, bool hold, InputTarget? target)
    {
        public IAudioInput Input { get; } = input;
        public InputTarget? Target { get; } = target;
        public CancellationTokenSource Cancel { get; } = new();
        public Stopwatch Clock { get; } = Stopwatch.StartNew();
        public Stopwatch FinishTime { get; } = new();
        public Stopwatch SinceProgress { get; } = new();
        public bool Delayed { get; set; }
        public CancellationTokenSource? Refinement { get; set; }
        public bool ShowOverlay { get; set; } = overlay;
        public bool Hold { get; } = hold;
        public int DisplayedSecond { get; set; }
        public string? Fault { get; set; }
    }

    internal const string RecordingErrorNotice = "录音失败，点击查看原因";
    private Session? _session;
    private readonly DispatcherTimer _ticker = new() { Interval = TimeSpan.FromMilliseconds(40) };

    private void OnShortcut()
    {
        if (_reviewing || _settings != null || _closing) return;
        if (_session != null)
        {
            if (!_session.Hold) EndListening(false);
            return;
        }
        if (_loading || _engine is null)
        {
            _overlay.ShowNotice(_loading ? "模型准备中，请稍后再试" : "请打开无键重新加载模型");
            return;
        }
        _ = BeginListeningAsync(true);
    }

    private async void ListenClick(object sender, RoutedEventArgs e)
    {
        if (_session?.Refinement is { } refinement) refinement.Cancel();
        else if (_session != null) EndListening(false);
        else if (_engine is null) await LoadEngineAsync();
        else await BeginListeningAsync(false);
    }

    private void CancelClick(object sender, RoutedEventArgs e) => EndListening(true);

    internal async Task BeginListeningAsync(bool shortcut)
    {
        if (_closing || _session != null || _engine is null || _loading || _settings != null) return;
        var window = shortcut ? InputTarget.GetForegroundWindow() : 0;
        var external = shortcut && !InputTarget.IsOwnWindow(window);
        var scene = external ? Preferences.SceneFor(InputTarget.ApplicationName(window)) : Scene.General;
        var style = _prefs.StyleFor(scene);
        using var target = external && _prefs.InsertAtCursor && style != WritingStyle.Notes
            ? InputTarget.Capture(window) : null;
        _source = null;
        var engine = _engine;
        Notify("");
        _overlay.Dismiss();
        try
        {
            var session = new Session(_newInput(_prefs.Device), external,
                shortcut && _prefs.Trigger == ActivationMode.Hold, target);
            _session = session;
            _hotkeys?.SetCancel(true);
            session.Input.Start();
            session.Clock.Restart();
            RenderRecording();
            if (external) _overlay.Begin();
            _ticker.Start();

            var token = session.Cancel.Token;
            void Preview(string phrase)
            {
                Dispatcher.InvokeAsync(() =>
                {
                    if (_session != session || token.IsCancellationRequested) return;
                    if (session.FinishTime.IsRunning) session.SinceProgress.Restart();
                    Partial.Text = phrase.Length > 23 ? "…" + phrase[^23..] : phrase;
                });
            }
            // Native inference and speech detection run off both the UI and the capture callback.
            var hotwords = engine.Enhanced || engine.Precision ? SpeechVocabulary.Hotwords(_prefs, style) : "";
            bool punctuation = _prefs.CleanSpeech && style != WritingStyle.Verbatim;
            var transcript = await Task.Run(() => engine.TranscribeDraftAsync(
                session.Input.Read(token), hotwords, punctuation, Preview, token), token);
            var raw = transcript.Raw;
            token.ThrowIfCancellationRequested();
            if (_closing) return;
            if (string.IsNullOrWhiteSpace(raw))
            {
                Feedback("没有听清，请靠近麦克风再试。", "没有听清，请再试一次", true);
                return;
            }

            var plan = DictationPlan.Create(_prefs, _writing, transcript.Punctuated, style, scene);
            bool semantic = false;
            if (plan.Notes is { CanRefine: true } draft && engine.SemanticNotes)
            {
                session.SinceProgress.Restart();
                SetState("正在提炼摘要", "Blue");
                if (session.ShowOverlay) Restore();
                Listening.Visibility = StopIcon.Visibility = Visibility.Collapsed;
                NotePreview.Text = plan.Text;
                NotePreview.ScrollToHome();
                NotePreview.Visibility = Visibility.Visible;
                ListenLabel.Text = "使用原句纪要";
                AutomationProperties.SetName(ListenButton, ListenLabel.Text);
                ListenButton.ToolTip = "跳过本地 AI 提炼，保留上方的原句和分类";
                ListenButton.IsEnabled = true;
                using var refine = CancellationTokenSource.CreateLinkedTokenSource(token);
                session.Refinement = refine;
                VoiceNotes? refined = null;
                try { refined = await Task.Run(() => engine.RefineAsync(draft, refine.Token), refine.Token); }
                catch (OperationCanceledException) when (refine.IsCancellationRequested) { }
                finally
                {
                    session.Refinement = null;
                    NotePreview.Text = "";
                    NotePreview.Visibility = Visibility.Collapsed;
                }
                token.ThrowIfCancellationRequested();
                if (_closing) return;
                if (refined != null && !refine.IsCancellationRequested)
                {
                    semantic = true;
                    plan = plan with { Text = refined.Render(), Notes = refined };
                }
            }
            var delivery = target is null || plan.Review != ReviewReason.None ? DeliveryResult.Preview :
                !DictationTiming.CanInsert(session.FinishTime.Elapsed) ? DeliveryResult.ManualOnly :
                await target.TryInsertAsync(plan.Text, token, () => _hotkeys?.IsTriggerDown == true,
                    () => DictationTiming.CanInsert(session.FinishTime.Elapsed));
            token.ThrowIfCancellationRequested();
            if (_closing) return;
            if (punctuation && engine.PunctuationUnavailable)
                Notify("标点模型未就绪，已保留听写。完整解压安装包后重启可恢复。", false);
            if (transcript.FellBack)
                Notify("精听未返回完整结果，已用内置模型补听，请核对原话。", false);
            _scene = scene;
            _resultStyle = style;
            _transcript = transcript;
            _hasResult = true;
            SetEditor(plan.Text, plan.Review);
            _lastNotes = plan.Notes;
            if (_prefs.LearnSelection && style != WritingStyle.Verbatim && delivery == DeliveryResult.Inserted) _source = target?.Source;
            var status = delivery switch
            {
                DeliveryResult.Inserted => "已提交输入",
                DeliveryResult.Blocked => "系统未接收输入",
                DeliveryResult.Preview => "仅预览",
                DeliveryResult.FocusChanged => "输入位置已改变",
                DeliveryResult.CannotVerify => "未确认输入框",
                DeliveryResult.ModifiersHeld => "组合键未松开",
                DeliveryResult.ManualOnly => "请手动复制",
                _ => "可能缺字，请先核对"
            };
            var sceneLabel = style == _prefs.StyleFor(Scene.General) ? "" : style switch
            {
                WritingStyle.Chat => "聊天 · ", WritingStyle.Natural => "自然 · ", _ => "原话 · "
            };
            if (plan.Notes != null) status = semantic ? "本地 AI 纪要" : "原句纪要";
            ResultNote.Text = $"{sceneLabel}{status}   ·   {session.Clock.Elapsed:mm\\:ss}   ·   {session.FinishTime.ElapsedMilliseconds} 毫秒";
            if (delivery is DeliveryResult.Inserted)
            {
                if (session.ShowOverlay)
                    _overlay.ShowNotice("已提交输入 · 点此纠错", 1700);
            }
            else if (session.ShowOverlay)
            {
                if (delivery == DeliveryResult.Preview)
                {
                    if (target != null && plan.Review != ReviewReason.None)
                        _overlay.ShowNotice(plan.Review == ReviewReason.Correction
                            ? "改口未输入 · 点此核对" : "列表未输入 · 点此预览", 6000);
                    else Restore();
                }
                else if (delivery == DeliveryResult.Incomplete)
                    _overlay.ShowNotice("可能缺字 · 先核对再补全", 5000);
                else _overlay.OfferCopy(status);
            }
        }
        catch (OperationCanceledException)
        {
            if (!_closing)
            {
                if (_session?.Fault is { } fault) Feedback(fault, "录音中断，点击查看原因", true);
                else Feedback("已取消本次听写。", "已取消", false);
            }
        }
        catch (Exception ex)
        {
            if (!_closing)
            {
                var message = ex is InvalidOperationException && ex.Message.Length > 0 && ex.Message[0] is >= '\u4e00' and <= '\u9fff'
                    ? ex.Message : "录音失败。请检查麦克风连接、系统麦克风权限和输入设备。";
                Notify(message);
                if (ex is MissingMicrophoneException) UseDefaultDevice.Visibility = Visibility.Visible;
                if (external) _overlay.ShowNotice(RecordingErrorNotice, 4000);
            }
        }
        finally
        {
            _ticker.Stop();
            _hotkeys?.SetCancel(false);
            var completed = _session;
            _session = null;
            if (completed != null)
            {
                completed.Cancel.Dispose();
                try { completed.Input.Dispose(); }
                catch (Exception) { if (!_closing) Notify("麦克风未正常关闭，请重启无键。"); }
            }
            if (_closing) engine.Dispose();
            else RenderIdle();
        }
    }

    private void Feedback(string message, string banner, bool warning)
    {
        Notify(message, warning);
        if (_session?.ShowOverlay == true) _overlay.ShowNotice(banner, warning ? 2800 : 1000);
    }

    private void RenderRecording()
    {
        SetState("正在听", "Recording");
        OptionsButton.IsEnabled = WordsButton.IsEnabled = false;
        Intro.Visibility = ResultPanel.Visibility = ModeGroup.Visibility = MicIcon.Visibility = Visibility.Collapsed;
        Listening.Visibility = CancelButton.Visibility = StopIcon.Visibility = Visibility.Visible;
        InputMeter.Reset();
        ClockText.Text = "00:00";
        Partial.Text = "正在听，停顿时会显示文字…";
        ListenLabel.Text = "结束听写";
        AutomationProperties.SetName(ListenButton, ListenLabel.Text);
        ListenButton.Background = (Brush)FindResource("Recording");
        ListenButton.ToolTip = "结束并识别";
        CancelButton.Content = _hotkeys?.CanCancel == true ? "取消  Esc" : "取消";
    }

    internal void EndListening(bool cancel)
    {
        var session = _session;
        if (session == null) return;
        if (cancel) session.Cancel.Cancel();
        if (session.FinishTime.IsRunning) return;
        session.Clock.Stop();
        session.FinishTime.Start();
        session.SinceProgress.Start();
        session.Input.Stop();
        if (_closing) return;
        SetState(cancel ? "取消中" : "识别中", "Blue");
        ListenButton.IsEnabled = false;
        ListenLabel.Text = cancel ? "正在取消" : "正在识别";
        if (session.ShowOverlay) _overlay.ShowNotice(cancel ? "正在取消…" : "正在识别…", 0);
    }

    private void Tick(object? sender, EventArgs args)
    {
        if (_session is not { } session) return;
        session.Target?.ObserveFocus();
        if (session.FinishTime.IsRunning)
        {
            if (session.Cancel.IsCancellationRequested) return;
            var waiting = session.FinishTime.Elapsed;
            if (DictationTiming.Timeout(session.Input.CaptureEnded, waiting, session.SinceProgress.Elapsed) is { } error)
            {
                session.Fault = error;
                EndListening(true);
            }
            else if (session.Refinement == null && !session.Delayed && !DictationTiming.CanInsert(waiting))
            {
                session.Delayed = true;
                ListenLabel.Text = "完成后预览";
                if (session.ShowOverlay) _overlay.ShowNotice("仍在识别 · 完成后可复制", 0);
            }
            return;
        }
        if (Environment.TickCount64 - session.Input.LastFrameTicks > 4000)
        {
            session.Fault = "麦克风没有返回声音，请检查连接和系统权限。";
            EndListening(true);
            return;
        }
        if (session.Clock.Elapsed.TotalSeconds >= DictationTiming.RecordingSeconds ||
            (session.Hold && _hotkeys is { IsTriggerDown: false }))
        {
            EndListening(false);
            return;
        }
        var elapsed = session.Clock.Elapsed;
        if (session.DisplayedSecond != (int)elapsed.TotalSeconds)
        {
            session.DisplayedSecond = (int)elapsed.TotalSeconds;
            ClockText.Text = elapsed.ToString(@"mm\:ss");
        }
        float level = session.Input.Level;
        InputMeter.Push(level);
        if (session.ShowOverlay) _overlay.UpdateLevel(level, ClockText.Text);
    }
}
