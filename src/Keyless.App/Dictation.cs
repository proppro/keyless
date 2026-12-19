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
        public long LastPaint { get; set; }
        public bool ShowOverlay { get; set; } = overlay;
        public bool Hold { get; } = hold;
        public int DisplayedSecond { get; set; }
        public string? Fault { get; set; }
        public string OnlineLabel { get; set; } = "";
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
        if (_loading || !Ready)
        {
            _overlay.ShowNotice(_loading ? "模型准备中，请稍后再试" : "请打开无键重新加载模型");
            return;
        }
        _ = BeginListeningAsync(true);
    }

    private async void ListenClick(object sender, RoutedEventArgs e)
    {
        if (_session != null) EndListening(false);
        else if (!Ready) await LoadEngineAsync();
        else await BeginListeningAsync(false);
    }

    private void CancelClick(object sender, RoutedEventArgs e) => EndListening(true);

    internal async Task BeginListeningAsync(bool shortcut)
    {
        if (_closing || _session != null || !Ready || _loading || _reviewing || _settings != null) return;
        var window = shortcut ? InputTarget.GetForegroundWindow() : 0;
        var external = shortcut && !InputTarget.IsOwnWindow(window);
        ShowPage(HomeButton);
        var options = _online;
        var online = options.Speech;
        using var focus = external && (_prefs.InsertAtCursor || online != null || options.Automatic || _book.KeepHistory)
            ? InputTarget.Capture(window) : null;
        var target = _prefs.InsertAtCursor ? focus : null;
        var scene = external ? Preferences.SceneFor(InputTarget.ApplicationName(window)) : Scene.General;
        var style = _prefs.StyleFor(scene);
        _source = null;
        var engine = _engine;
        Notify("");
        _overlay.Dismiss();
        try
        {
            var session = new Session(_newInput(_prefs.Device), external,
                shortcut && _prefs.Trigger == ActivationMode.Hold, focus);
            _session = session;
            _hotkeys?.SetCancel(true);
            session.Input.Start();
            session.Clock.Restart();
            RenderRecording();
            bool auto = options.SendsDraft(style, _prefs.CleanSpeech);
            session.OnlineLabel = online != null ? (auto ? "千问 · 在线整理" : "千问") : auto ? "在线整理" : "";
            if (external) _overlay.Begin(session.OnlineLabel);
            // Check key release promptly, while leaving microphone and waveform updates at 25 Hz.
            _ticker.Interval = TimeSpan.FromMilliseconds(session.Hold ? 15 : DictationTiming.FrameMilliseconds);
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
            // Capture starts immediately. Verify the original control before any network request.
            string? notice = null;
            bool rememberHistory = _book.KeepHistory;
            if ((online != null || auto || rememberHistory) && focus != null && !await focus.CanStartOnlineAsync())
            {
                token.ThrowIfCancellationRequested();
                if (engine == null)
                {
                    Feedback("未确认输入框，未发送音频。请在主窗口试说。", "未确认输入框，已取消", true);
                    return;
                }
                online = null;
                auto = false;
                rememberHistory = false;
                session.OnlineLabel = "本机";
                if (session.ShowOverlay && !session.FinishTime.IsRunning) _overlay.Begin(session.OnlineLabel);
                notice = "未确认输入框，仅本机处理，本次不记入历史。";
            }
            bool punctuation = _prefs.CleanSpeech && style != WritingStyle.Verbatim;
            var (transcript, fallback) = await Task.Run(() => TranscribeAsync(
                session.Input.Read(token), engine, online, _prefs, style, punctuation, Preview, token), token);
            if (fallback) notice = "千问识别未完成，已改用本机识别。请检查网络和服务配置。";
            var raw = transcript.Raw;
            token.ThrowIfCancellationRequested();
            if (_closing) return;
            if (string.IsNullOrWhiteSpace(raw))
            {
                Feedback("没有听清，请靠近麦克风再试。", "没有听清，请再试一次", true);
                return;
            }

            var plan = ComposePreview(transcript.Punctuated, raw, scene, style);
            auto &= plan.Review == ReviewReason.None && DictationTiming.ShouldPolish(plan.Text);
            if (auto && focus != null && !await focus.StillEditableAsync())
            {
                auto = rememberHistory = false;
                notice = "输入位置已改变，已跳过在线整理和本次历史记录。";
            }
            token.ThrowIfCancellationRequested();
            if (auto && options.Polish is { } polish)
            {
                var preview = await polish.PreviewAsync(plan, style, token);
                token.ThrowIfCancellationRequested();
                if (_closing) return;
                plan = preview.Plan;
                notice ??= preview.Notice;
            }
            var delivery = target is null || plan.Review != ReviewReason.None ? DeliveryResult.Preview :
                !DictationTiming.CanInsert(session.FinishTime.Elapsed) ? DeliveryResult.ManualOnly :
                await target.TryInsertAsync(plan.Text, token, () => _hotkeys?.IsTriggerDown == true,
                    () => DictationTiming.CanInsert(session.FinishTime.Elapsed));
            token.ThrowIfCancellationRequested();
            if (_closing) return;
            if (rememberHistory && focus != null && delivery != DeliveryResult.Inserted)
            {
                rememberHistory = delivery is not (DeliveryResult.FocusChanged or DeliveryResult.CannotVerify)
                    && await focus.StillEditableAsync();
                token.ThrowIfCancellationRequested();
                if (_closing) return;
            }
            if (notice != null) Notify(notice, false);
            else if (punctuation && (online == null || fallback) && engine?.PunctuationUnavailable == true)
                Notify("标点模型未就绪，已保留听写。完整解压安装包后重启可恢复。", false);
            _scene = scene;
            _resultStyle = style;
            _transcript = transcript;
            _hasResult = true;
            SetEditor(plan.Text, plan.Review);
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
            var sceneLabel = style == _prefs.Style ? "" : style switch
            {
                WritingStyle.Chat => "聊天 · ", WritingStyle.Natural => "自然 · ", _ => "原话 · "
            };
            var provider = online != null ? (fallback ? "本机回退 · " : "千问 · ") : "";
            ResultNote.Text = $"{provider}{sceneLabel}{status}   ·   {session.Clock.Elapsed:mm\\:ss}   ·   {session.FinishTime.ElapsedMilliseconds} 毫秒";
            if (rememberHistory)
                CommitBook(_book.Record(raw, plan.Text, scene, style));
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
                        _overlay.ShowNotice(plan.Review switch
                        {
                            ReviewReason.Memory => "个人记忆 · 点此核对",
                            ReviewReason.Online => "在线改写 · 点此核对",
                            ReviewReason.Correction => "改口未输入 · 点此核对",
                            _ => "列表未输入 · 点此预览"
                        }, 6000);
                    else Restore();
                }
                else if (delivery == DeliveryResult.Incomplete)
                    _overlay.ShowNotice("可能缺字 · 先核对再补全", 5000);
                else _overlay.OfferCopy(status);
            }
        }
        catch (OnlineSpeechException ex)
        {
            if (!_closing) Feedback(ex.Message, "在线识别失败，点击查看", true);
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
            _spaceHeld = false;
            _hotkeys?.SetCancel(false);
            var completed = _session;
            _session = null;
            if (completed != null)
            {
                completed.Cancel.Dispose();
                try { completed.Input.Dispose(); }
                catch (Exception) { if (!_closing) Notify("麦克风未正常关闭，请重启无键。"); }
            }
            if (_closing) engine?.Dispose();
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
        SetState(_online.Speech == null ? "正在听" : "千问听写", "Recording");
        OnlineButton.IsEnabled = OptionsButton.IsEnabled = Navigation.IsEnabled = false;
        TryButton.Visibility = Visibility.Collapsed;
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
            else if (!session.Delayed && !DictationTiming.CanInsert(waiting))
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
        if (elapsed.TotalMilliseconds - session.LastPaint < DictationTiming.FrameMilliseconds - 3) return;
        session.LastPaint = (long)elapsed.TotalMilliseconds;
        float level = session.Input.Level;
        Ribbon.Push(level);
        InputMeter.Push(level);
        if (session.ShowOverlay) _overlay.UpdateLevel(level, ClockText.Text);
    }
}
