using System.ComponentModel;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using Keyless.App.Audio;
using Keyless.App.Native;
using Keyless.Core;
using Keyless.Speech;
using Forms = System.Windows.Forms;

namespace Keyless.App;

public partial class MainWindow : Window
{
    private readonly PreferencesStore _store;
    private readonly Func<string, IAudioInput> _newInput;
    private readonly bool _useShell;
    private readonly OverlayWindow _overlay = new();
    private Preferences _prefs;
    private OnlineOptions _online = new();
    private bool Ready => _engine != null || _online.Speech != null;
    private Writing _writing;
    private SpeechEngine? _engine;
    internal bool EngineReady => _engine is not null;
    private Hotkeys? _hotkeys;
    private Forms.NotifyIcon? _tray;
    private System.Drawing.Icon? _trayImage;
    private SettingsWindow? _settings;
    private bool _closing, _loading, _rendering, _edited, _trayHintShown;
    private Transcript _transcript = new("", "");
    private string DraftSource => _resultStyle == WritingStyle.Verbatim || !_prefs.CleanSpeech
        ? _transcript.Raw : _transcript.Punctuated;
    private bool _hasResult;
    private bool _bindFailed;
    private bool _loadFailed;

    public MainWindow() : this(new PreferencesStore(Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Keyless", "settings.json")),
        device => new Microphone(device), true) { }

    internal MainWindow(PreferencesStore store, Func<string, IAudioInput> createInput, bool useShell)
    {
        _store = store;
        _libraryStore = new LibraryStore(store.LibraryPath,
            bytes => ProtectedData.Protect(bytes, null, DataProtectionScope.CurrentUser),
            bytes => ProtectedData.Unprotect(bytes, null, DataProtectionScope.CurrentUser));
        _newInput = createInput;
        _useShell = useShell;
        _prefs = _store.Load(out bool recovered);
        _writing = new Writing(_prefs.Words, _prefs.TechnicalTerms);
        InitializeComponent();
        if (_useShell)
        {
            var area = SystemParameters.WorkArea;
            var scale = Math.Min(area.Width / MinWidth, area.Height / MinHeight);
            if (scale is > 0 and < 1)
            {
                MinWidth *= scale;
                MinHeight *= scale;
                ((FrameworkElement)Content).LayoutTransform = new ScaleTransform(scale, scale);
            }
            Width = Math.Min(Width, area.Width);
            Height = Math.Min(Height, area.Height);
        }
        DemoChat.IsChecked = true;
        ShowPage(HomeButton);
        LoadPersonalData();
        Deactivated += (_, _) =>
        {
            if (_spaceHeld) { _spaceHeld = false; EndListening(true); }
        };
        _overlay.Finish += () => EndListening(false);
        _overlay.Cancel += () => EndListening(true);
        _overlay.Open += OpenResult;
        _overlay.Copy += () =>
        {
            if (_session != null || !_hasResult || _closing) return;
            if (CopyPreview()) _overlay.ShowDone("已复制");
            else OpenResult();
        };
        _ticker.Tick += Tick;
        _suggest.Tick += (_, _) => { _suggest.Stop(); OfferWord(); };
        RenderMode();
        RenderHint();
        if (recovered) Notify("原设置无法读取，已临时使用默认设置。");
        if (_useShell) Loaded += async (_, _) =>
        {
            if (!_loading && !_loadFailed && _engine is null) await LoadEngineAsync();
        };
        StateChanged += (_, _) =>
        {
            Padding = WindowState == WindowState.Maximized
                ? SystemParameters.WindowResizeBorderThickness : new Thickness(0);
            if (WindowState == WindowState.Minimized && _session is not null) ShowSessionStrip();
        };
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        if (!_useShell) return;
        _hotkeys = new Hotkeys(new WindowInteropHelper(this).Handle);
        _hotkeys.Dictate += OnShortcut;
        _hotkeys.Cancel += () => EndListening(true);
        _bindFailed = !_hotkeys.Bind(_prefs.Shortcut);
        _hotkeys.Learn += LearnSelection;
        if (!_hotkeys.SetLearn(_prefs.LearnSelection))
            Notify("Ctrl + Alt + K 已被占用，仍可在无键中修改并记住写法。");

        using var icon = Application.GetResourceStream(new Uri("pack://application:,,,/Keyless;component/Assets/Keyless.ico")).Stream;
        _trayImage = new System.Drawing.Icon(icon, 32, 32);
        var menu = new Forms.ContextMenuStrip();
        menu.Items.Add("打开无键", null, (_, _) => Restore());
        menu.Items.Add("个人词典", null, (_, _) => ShowSettings(true));
        menu.Items.Add("偏好设置", null, (_, _) => ShowSettings(false));
        var login = new Forms.ToolStripMenuItem("登录 Windows 后在托盘启动");
        menu.Items.Add(login);
        menu.Opening += (_, _) =>
        {
            try { login.Checked = LoginLaunch.Enabled(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
            {
                login.Enabled = false;
            }
        };
        login.Click += (_, _) =>
        {
            try { LoginLaunch.Toggle(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or System.Security.SecurityException)
            {
                Restore();
                Notify("无法更新登录启动设置，请检查 Windows 权限。");
            }
        };
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add("退出无键", null, (_, _) => Quit());
        _tray = new Forms.NotifyIcon { Icon = _trayImage, Visible = true, Text = "无键", ContextMenuStrip = menu };
        _tray.MouseClick += (_, args) => { if (args.Button == Forms.MouseButtons.Left) Restore(); };
        RenderHint();
    }

    internal async Task StartInTrayAsync()
    {
        new WindowInteropHelper(this).EnsureHandle();
        await LoadEngineAsync();
        if (_bindFailed || _loadFailed) Restore();
    }

    internal async Task LoadEngineAsync(string? modelDirectory = null)
    {
        if (_loading || _session is not null || _closing) return;
        _loading = true;
        if (_loadFailed) Notify("");
        _loadFailed = false;
        Navigation.IsEnabled = TryButton.IsEnabled = ListenButton.IsEnabled = OnlineButton.IsEnabled = OptionsButton.IsEnabled = false;
        ListenLabel.Text = "正在准备";
        SetState("准备模型", "Muted");
        _engine?.Dispose();
        _engine = null;
        RenderHint();
        var language = _prefs.Language == SpeechLanguage.Auto ? "auto" : "zh";
        try
        {
            var folder = modelDirectory ?? Path.Combine(AppContext.BaseDirectory, "models");
            var engine = await Task.Run(() => new SpeechEngine(folder, language: language));
            if (_closing) { engine.Dispose(); return; }
            _engine = engine;
        }
        catch (Exception ex)
        {
            _loadFailed = true;
            Notify(ex switch
            {
                FileNotFoundException or DirectoryNotFoundException or InvalidDataException =>
                    "模型缺失或损坏。请完整解压下载包，保留 models 文件夹后重试。",
                UnauthorizedAccessException => "无法读取模型，请解压到有读取权限的文件夹。",
                DllNotFoundException => "缺少运行组件。请完整解压 Windows x64 版本，检查 VC++ 运行库。",
                _ => "模型加载失败。请检查剩余内存并重新打开无键。"
            });
        }
        finally
        {
            _loading = false;
            if (!_closing) RenderIdle();
        }
    }

    private void SetState(string label, string brush)
    {
        StateText.Text = label;
        StateLight.Fill = (Brush)FindResource(brush);
        if (_tray is not null) _tray.Text = $"无键 · {label} · {ShortcutSpec.Get(_prefs.Shortcut).Label}";
    }

    private void RenderHint()
    {
        var key = ShortcutSpec.Get(_prefs.Shortcut);
        Keycaps.Children.Clear();
        if (!Ready)
        {
            Headline.Text = _loadFailed ? "离线模型未就绪" : "正在准备离线模型";
            Hint.Text = _loadFailed ? "解决下方问题后，点击「重新加载」。" : "显示「离线就绪」后就可以开始听写。";
            ListenButton.ToolTip = _loadFailed ? "重新加载本地模型" : "模型准备中，请稍候";
            return;
        }
        foreach (var name in key.Label.Split(" + "))
        {
            if (Keycaps.Children.Count != 0)
                Keycaps.Children.Add(new TextBlock
                {
                    Text = "+", Foreground = (Brush)FindResource("Muted"), FontSize = 12,
                    Margin = new Thickness(4, 0, 4, 2), VerticalAlignment = VerticalAlignment.Center
                });
            Keycaps.Children.Add(new Border
            {
                Background = (Brush)FindResource("Paper"), BorderBrush = new SolidColorBrush(Color.FromRgb(220, 220, 226)),
                BorderThickness = new Thickness(1, 1, 1, 2.5), CornerRadius = new CornerRadius(6),
                Padding = new Thickness(8, 2, 8, 3),
                Child = new TextBlock
                {
                    Foreground = (Brush)FindResource("Quiet"), FontSize = 12, FontWeight = FontWeights.Medium,
                    Text = name, MinWidth = 24, TextAlignment = TextAlignment.Center
                }
            });
        }
        var hold = _prefs.Trigger == ActivationMode.Hold;
        Headline.Text = _bindFailed ? "这个快捷键已被占用" : hold ? "全局按住说话" : "全局开始 / 结束";
        Hint.Text = _bindFailed ? "可自动查找空闲快捷键。"
            : "在此按住空格试说，松开预览。全局快捷键" + (_prefs.InsertAtCursor ? "输入到光标位置。" : "只在本机预览。");
        ListenButton.ToolTip = "在这里试说，结果留在无键中";
    }

    private void RenderIdle()
    {
        if (_loading) return;
        var ready = Ready;
        OnlineButton.Content = _online.Speech != null || _online.Polish != null ? "在线服务 · 已启用" : "在线服务";
        OnlineButton.Foreground = (Brush)FindResource(_online.Speech != null || _online.Polish != null ? "Ink" : "Muted");
        SetState(!ready ? "模型未就绪" : _bindFailed ? "快捷键冲突" :
                 _online.Speech != null ? "千问实时" : _online.Automatic ? "在线整理" :
                 _engine?.Enhanced == true ? "增强版就绪" : "离线就绪",
                 !ready || _bindFailed ? "Alert" : "Success");
        Navigation.IsEnabled = TryButton.IsEnabled = ListenButton.IsEnabled = OnlineButton.IsEnabled = OptionsButton.IsEnabled = true;
        TryButton.Visibility = Visibility.Visible;
        Ribbon.Reset();
        ListenButton.Background = (Brush)FindResource("Violet");
        ListenLabel.Text = ready ? "开始听写" : "重新加载";
        AutomationProperties.SetName(ListenButton, ListenLabel.Text);
        ModeGroup.Visibility = MicIcon.Visibility = Visibility.Visible;
        CancelButton.Visibility = Listening.Visibility = StopIcon.Visibility = Visibility.Collapsed;
        Intro.Visibility = _hasResult ? Visibility.Collapsed : Visibility.Visible;
        ResultPanel.Visibility = _hasResult ? Visibility.Visible : Visibility.Collapsed;
        RepairShortcut.Visibility = _bindFailed ? Visibility.Visible : Visibility.Collapsed;
        RenderHint();
    }

    private void FindShortcut(object sender, RoutedEventArgs e)
    {
        foreach (var key in ShortcutSpec.All)
        {
            if (Apply(_prefs with { Shortcut = key.Value }, true) is { } error)
            {
                if (error.StartsWith("快捷键被占用", StringComparison.Ordinal)) continue;
                Notify(error);
                return;
            }
            RenderIdle();
            Notify($"快捷键已设为 {key.Label}", false);
            return;
        }
        Notify("快捷键都被占用了，仍可用下方按钮听写。");
    }

    private void RenderMode()
    {
        _rendering = true;
        OriginalMode.IsChecked = _prefs.Style == WritingStyle.Verbatim;
        NaturalMode.IsChecked = _prefs.Style == WritingStyle.Natural;
        ChatMode.IsChecked = _prefs.Style == WritingStyle.Chat;
        _rendering = false;
    }

    private void SwitchMicrophone(object sender, RoutedEventArgs e)
    {
        if (_session != null || _closing) return;
        if (Apply(_prefs with { Device = "" }) is { } error) { Notify(error); return; }
        Notify("已改用系统默认麦克风。请重新开始听写。", false);
    }

    private void Notify(string text, bool warning = true)
    {
        UseDefaultDevice.Visibility = Visibility.Collapsed;
        Message.Text = text;
        Message.Foreground = (Brush)FindResource(warning ? "Alert" : "Muted");
        MessageBar.Visibility = text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    private void SetEditor(string text, ReviewReason review = ReviewReason.None)
    {
        _rendering = true;
        _suggest.Stop();
        _source = null;
        _selected = null;
        _baseline = text;
        OriginalText.Text = _transcript.Raw;
        OriginalText.ScrollToHome();
        StyleNote.Text = "整理结果  ·  " + PersonalLibrary.Scope(_scene, _resultStyle);
        RememberButton.IsEnabled = _resultStyle != WritingStyle.Verbatim && !_libraryLocked;
        RememberButton.ToolTip = _resultStyle == WritingStyle.Verbatim ? "原话模式不使用记忆" : "确认后保存本机整句记忆";
        _undoLearning = null;
        Learn.Visibility = Visibility.Collapsed;
        Editor.IsUndoEnabled = false;
        Editor.Text = text;
        Editor.IsUndoEnabled = true;
        Editor.ScrollToHome();
        _reviewReason = review;
        Compare.Visibility = review == ReviewReason.None ? Visibility.Collapsed : Visibility.Visible;
        Compare.Content = review switch
        {
            ReviewReason.Correction => "已整理改口 · 核对原话",
            ReviewReason.Online => "在线改写 · 核对原话",
            ReviewReason.Memory => "个人记忆 · 核对原话",
            _ => "已分成列表 · 核对原话"
        };
        CopyLabel.Text = "复制";
        _edited = false;
        _rendering = false;
        RefreshSpellingHint();
    }

    private void TextEdited(object sender, TextChangedEventArgs e)
    {
        if (_rendering || !_hasResult) return;
        SpellingHint.Visibility = Visibility.Collapsed;
        _edited = Editor.Text != _baseline;
        _source = null;
        _suggest.Stop();
        if (_edited) _undoLearning = null;
        Learn.Visibility = Visibility.Collapsed;
        _suggest.Start();
        ResultNote.Text = "已手动编辑";
        CopyLabel.Text = "复制";
    }

    private void ClearText(object sender, RoutedEventArgs e)
    {
        _hasResult = false;
        _transcript = new("", "");
        SetEditor("");
        Notify("");
        RenderIdle();
    }

    private void CopyText(object sender, RoutedEventArgs e) => CopyPreview();

    private bool CopyPreview()
    {
        if (Editor.Text.Length == 0) { Notify("没有可以复制的文字。"); return false; }
        try
        {
            Clipboard.SetText(Editor.Text, TextDataFormat.UnicodeText);
            CopyLabel.Text = "已复制";
            Notify("");
            return true;
        }
        catch (Exception)
        {
            Notify("剪贴板正忙，请重试，或选中文字后按 Ctrl + C。");
            return false;
        }
    }

    private void ChangeMode(object sender, RoutedEventArgs e)
    {
        if (_rendering || !IsInitialized) return;
        var style = sender == OriginalMode ? WritingStyle.Verbatim :
            sender == ChatMode ? WritingStyle.Chat : WritingStyle.Natural;
        if (Apply(_prefs with { Style = style }) is { } error)
        {
            RenderMode();
            Notify(error);
            return;
        }
        RefreshDemo();
        if (!_edited) _resultStyle = style;
        Reformat();
    }

    private void Reformat()
    {
        if (_edited)
        {
            Notify("已保留手动修改，新写法将在下次听写时生效。", false);
            return;
        }
        if (!_hasResult) return;
        var plan = ComposePreview(DraftSource, _transcript.Raw, _scene, _resultStyle);
        if (Editor.Text != plan.Text || plan.Review != _reviewReason)
        {
            SetEditor(plan.Text, plan.Review);
            ResultNote.Text = "仅更改当前预览";
        }
        else
        {
            StyleNote.Text = "整理结果  ·  " + PersonalLibrary.Scope(_scene, _resultStyle);
            RememberButton.IsEnabled = _resultStyle != WritingStyle.Verbatim && !_libraryLocked;
            RefreshSpellingHint();
        }
    }

    private string? Apply(Preferences next, bool retryShortcut = false)
    {
        bool changingKey = _hotkeys != null && (_prefs.Shortcut != next.Shortcut || (_bindFailed && retryShortcut));
        if (changingKey && !_hotkeys!.Bind(next.Shortcut))
            return "快捷键被占用，请换一个组合。";
        bool changingLearn = _hotkeys != null && (_prefs.LearnSelection != next.LearnSelection ||
            (retryShortcut && next.LearnSelection && !_hotkeys.CanLearn));
        if (changingLearn && !_hotkeys!.SetLearn(next.LearnSelection))
        {
            if (changingKey) _bindFailed = !_hotkeys!.Bind(_prefs.Shortcut);
            return "Ctrl + Alt + K 已被占用，请关闭跨应用纠错或释放该组合。";
        }
        try
        {
            _store.Save(next);
            // SettingsWindow creates a fresh array on dictionary edits. Keep the index on style changes.
            if (!ReferenceEquals(_prefs.Words, next.Words) || next.TechnicalTerms != _prefs.TechnicalTerms)
                _writing = new Writing(next.Words, next.TechnicalTerms);
            _prefs = next;
            _bindFailed = _hotkeys is { Ready: false };
            return null;
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException)
        {
            if (changingLearn) _hotkeys!.SetLearn(_prefs.LearnSelection);
            if (changingKey) _bindFailed = !_hotkeys!.Bind(_prefs.Shortcut);
            return ex is ArgumentException ? ex.Message : "无法保存设置，请检查磁盘空间和文件权限。";
        }
    }

    private void OpenOnline(object sender, RoutedEventArgs e)
    {
        if (_reviewing || _settings != null || _loading || _session != null || _closing) return;
        _reviewing = true;
        try
        {
            var dialog = new OnlineWindow(_online) { Owner = this };
            if (dialog.ShowDialog() != true || _closing) return;
            _online = dialog.Options;
            RenderIdle();
            Notify(!Ready ? "请重新加载本机模型，或启用千问实时识别。" :
                _online.Speech != null ? "使用千问实时识别，音频会发送至云端。" :
                _online.Automatic ? "语音在本机识别，草稿将自动发送至 " + _online.Polish!.Name + "。" :
                _online.Polish != null ? "在「整理」中点击 " + _online.Polish.Name + " 可发送当前草稿。" :
                "已恢复离线。", !Ready);
        }
        finally { _reviewing = false; }
    }

    private void OpenOptions(object sender, RoutedEventArgs e) => ShowSettings(false);
    private void OpenWords(object sender, RoutedEventArgs e) => ShowSettings(true);

    private async void ShowSettings(bool words)
    {
        Restore();
        if (_reviewing || _settings != null || _loading || _session != null || _closing) return;
        var original = _prefs;
        _settings = new SettingsWindow(_prefs, words, next => Apply(next, !words)) { Owner = this };
        var saved = _settings.ShowDialog() == true;
        _settings = null;
        if (_closing) return;
        if (saved)
        {
            Notify("");
            if (!_prefs.LearnSelection) _source = null;
            if (words || original.TechnicalTerms != _prefs.TechnicalTerms || original.CleanSpeech != _prefs.CleanSpeech ||
                original.Ending(_scene) != _prefs.Ending(_scene))
            {
                _undoLearning = null;
                OfferWord();
                Reformat();
            }
            if (_page == StylesButton) LoadStyles();
            if (original.Language != _prefs.Language) { await LoadEngineAsync(); return; }
        }
        RenderIdle();
    }

    // A click on a non-interactive area restores press-to-talk after editing.
    // Text boxes and buttons handle their own mouse events and keep normal keyboard input.
    private void FocusDesk(object sender, MouseButtonEventArgs e)
    {
        if (_session == null && Ready) ListenButton.Focus();
    }

    private bool _spaceHeld;

    private void OnWindowKeyUp(object sender, KeyEventArgs e)
    {
        if (!_spaceHeld || e.Key != Key.Space) return;
        e.Handled = true;
        _spaceHeld = false;
        EndListening(false);
    }

    private void OnWindowKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Space && _page == HomeButton && Keyboard.Modifiers == ModifierKeys.None &&
            Keyboard.FocusedElement is not (System.Windows.Controls.Primitives.TextBoxBase or PasswordBox or ComboBox) &&
            (Keyboard.FocusedElement is not System.Windows.Controls.Primitives.ButtonBase || ListenButton.IsKeyboardFocused))
        {
            if (_spaceHeld || _session == null && Ready && !_loading && !_reviewing)
            {
                e.Handled = true;
                if (!e.IsRepeat && !_spaceHeld) { _spaceHeld = true; _ = BeginListeningAsync(false); }
            }
            return;
        }
        if (e.Key != Key.Escape) return;
        e.Handled = true;
        if (_session is not null) EndListening(true);
        else HideToTray();
    }

    private void MinimizeWindow(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    private void HideWindow(object sender, RoutedEventArgs e) => HideToTray();

    private void HideToTray()
    {
        if (_tray is null) return;
        Hide();
        if (_session != null) ShowSessionStrip();
        else if (!_trayHintShown)
        {
            _trayHintShown = true;
            _overlay.ShowNotice("已收至托盘，点击此处可打开");
        }
    }

    private void ShowSessionStrip()
    {
        if (_session is not { } session) return;
        session.ShowOverlay = true;
        if (session.FinishTime.IsRunning) _overlay.ShowNotice("正在识别…", 0);
        else _overlay.Begin(session.OnlineLabel);
    }

    internal void Restore()
    {
        if (_closing) return;
        _overlay.Dismiss();
        if (_session is { } session) session.ShowOverlay = false;
        if (!IsVisible) Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        if (_settings != null) _settings.Activate();
        else Activate();
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (!_closing && _useShell)
        {
            e.Cancel = true;
            HideToTray();
        }
        base.OnClosing(e);
    }

    internal void PrepareShutdown()
    {
        if (_closing) return;
        _closing = true;
        _online = new();
        _suggest.Stop();
        _ticker.Stop();
        _hotkeys?.Dispose();
        _hotkeys = null;
        _overlay.Dismiss();
        _overlay.Close();
        if (_tray != null)
        {
            _tray.Visible = false;
            _tray.ContextMenuStrip?.Dispose();
            _tray.Dispose();
        }
        _trayImage?.Dispose();
        if (_session != null) EndListening(true);
        else _engine?.Dispose();
    }

    private void Quit()
    {
        PrepareShutdown();
        Application.Current.Shutdown();
    }
}
