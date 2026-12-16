using System.ComponentModel;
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
    private Writing _writing;
    private SpeechEngine? _engine;
    internal bool EngineReady => _engine is not null;
    private Hotkeys? _hotkeys;
    private Forms.NotifyIcon? _tray;
    private System.Drawing.Icon? _trayImage;
    private SettingsWindow? _settings;
    private bool _closing, _loading, _rendering, _edited, _trayHintShown;
    private string _raw = "";
    private bool _hasResult;
    private bool _bindFailed;
    private bool _loadFailed;

    public MainWindow() : this(new PreferencesStore(Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Keyless", "settings.json")),
        device => new Microphone(device), true) { }

    internal MainWindow(PreferencesStore store, Func<string, IAudioInput> createInput, bool useShell)
    {
        _store = store;
        _newInput = createInput;
        _useShell = useShell;
        _prefs = _store.Load(out bool recovered);
        _writing = new Writing(_prefs.Words, _prefs.TechnicalTerms);
        InitializeComponent();
        _overlay.Finish += () => EndListening(false);
        _overlay.Cancel += () => EndListening(true);
        _overlay.Open += Restore;
        _ticker.Tick += Tick;
        _suggest.Tick += (_, _) => { _suggest.Stop(); OfferWord(); };
        RenderMode();
        RenderHint();
        if (recovered) Notify("原设置无法读取，已临时使用默认设置。");
        if (_useShell) Loaded += async (_, _) => await LoadEngineAsync();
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

        using var icon = Application.GetResourceStream(new Uri("pack://application:,,,/Keyless;component/Assets/Keyless.ico")).Stream;
        _trayImage = new System.Drawing.Icon(icon, 32, 32);
        var menu = new Forms.ContextMenuStrip();
        menu.Items.Add("打开无键", null, (_, _) => Restore());
        menu.Items.Add("个人词典", null, (_, _) => ShowSettings(true));
        menu.Items.Add("偏好设置", null, (_, _) => ShowSettings(false));
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add("退出无键", null, (_, _) => Quit());
        _tray = new Forms.NotifyIcon { Icon = _trayImage, Visible = true, Text = "无键", ContextMenuStrip = menu };
        _tray.MouseClick += (_, args) => { if (args.Button == Forms.MouseButtons.Left) Restore(); };
        RenderHint();
    }

    internal async Task LoadEngineAsync(string? modelDirectory = null)
    {
        if (_loading || _session is not null || _closing) return;
        _loading = true;
        if (_loadFailed) Notify("");
        _loadFailed = false;
        ListenButton.IsEnabled = OptionsButton.IsEnabled = WordsButton.IsEnabled = false;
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
        if (_engine is null)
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
                    Text = "+", Foreground = (Brush)FindResource("Muted"), FontSize = 15,
                    Margin = new Thickness(9, 0, 9, 2), VerticalAlignment = VerticalAlignment.Center
                });
            Keycaps.Children.Add(new Border
            {
                Background = (Brush)FindResource("Paper"), BorderBrush = new SolidColorBrush(Color.FromRgb(220, 220, 226)),
                BorderThickness = new Thickness(1, 1, 1, 2.5), CornerRadius = new CornerRadius(9),
                Padding = new Thickness(15, 6, 15, 7),
                Child = new TextBlock
                {
                    Foreground = (Brush)FindResource("Ink"), FontSize = 17, FontWeight = FontWeights.SemiBold,
                    Text = name, MinWidth = 24, TextAlignment = TextAlignment.Center
                }
            });
        }
        var hold = _prefs.Trigger == ActivationMode.Hold;
        Headline.Text = _bindFailed ? "这个快捷键已被占用" : hold ? "在输入框里按住快捷键" : "在输入框里按下快捷键";
        Hint.Text = _bindFailed ? "在设置中换一个快捷键，或点击下方按钮听写。"
            : (hold ? "说完松开，" : "说完再按一次，") + (_prefs.InsertAtCursor ? "文字就会出现在光标处。" : "在无键里预览并复制文字。");
        ListenButton.ToolTip = "在这里试说，结果留在无键中";
    }

    private void RenderIdle()
    {
        if (_loading) return;
        var ready = _engine is not null;
        SetState(!ready ? "模型未就绪" : _bindFailed ? "快捷键冲突" : "离线就绪",
                 !ready || _bindFailed ? "Alert" : "Success");
        ListenButton.IsEnabled = OptionsButton.IsEnabled = WordsButton.IsEnabled = true;
        ListenButton.Background = (Brush)FindResource("Blue");
        ListenLabel.Text = ready ? "开始听写" : "重新加载";
        AutomationProperties.SetName(ListenButton, ListenLabel.Text);
        ModeGroup.Visibility = MicIcon.Visibility = Visibility.Visible;
        CancelButton.Visibility = Listening.Visibility = StopIcon.Visibility = Visibility.Collapsed;
        Intro.Visibility = _hasResult ? Visibility.Collapsed : Visibility.Visible;
        ResultPanel.Visibility = _hasResult ? Visibility.Visible : Visibility.Collapsed;
        RenderHint();
    }

    private void RenderMode()
    {
        _rendering = true;
        OriginalMode.IsChecked = _prefs.Style == WritingStyle.Verbatim;
        NaturalMode.IsChecked = _prefs.Style == WritingStyle.Natural;
        ChatMode.IsChecked = _prefs.Style == WritingStyle.Chat;
        _rendering = false;
    }

    private void Notify(string text, bool warning = true)
    {
        Message.Text = text;
        Message.Foreground = (Brush)FindResource(warning ? "Alert" : "Muted");
        MessageBar.Visibility = text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    private void SetEditor(string text)
    {
        _rendering = true;
        _suggest.Stop();
        _baseline = text;
        _lastLearned = null;
        Learn.Visibility = Visibility.Collapsed;
        Editor.Text = text;
        Editor.ScrollToHome();
        CopyLabel.Text = "复制";
        _edited = false;
        _rendering = false;
    }

    private void TextEdited(object sender, TextChangedEventArgs e)
    {
        if (_rendering || !_hasResult) return;
        _edited = true;
        _suggest.Stop();
        if (_lastLearned is null) Learn.Visibility = Visibility.Collapsed;
        _suggest.Start();
        ResultNote.Text = "已手动编辑";
        CopyLabel.Text = "复制";
    }

    private void ClearText(object sender, RoutedEventArgs e)
    {
        _hasResult = false;
        _raw = "";
        SetEditor("");
        Notify("");
        RenderIdle();
    }

    private void CopyText(object sender, RoutedEventArgs e)
    {
        if (Editor.Text.Length == 0) { Notify("没有可以复制的文字。"); return; }
        try
        {
            Clipboard.SetText(Editor.Text, TextDataFormat.UnicodeText);
            CopyLabel.Text = "已复制";
            Notify("");
        }
        catch (Exception)
        {
            Notify("剪贴板正忙，请重试，或选中文字后按 Ctrl + C。");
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
        _resultStyle = style;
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
        var output = _writing.Format(_raw, _resultStyle);
        if (Editor.Text != output)
        {
            SetEditor(output);
            ResultNote.Text = "仅更改当前预览";
        }
    }

    private string? Apply(Preferences next, bool retryShortcut = false)
    {
        bool changingKey = _hotkeys != null && (_prefs.Shortcut != next.Shortcut || (_bindFailed && retryShortcut));
        if (changingKey && !_hotkeys!.Bind(next.Shortcut))
            return "快捷键被占用，请换一个组合。";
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
            if (changingKey) _bindFailed = !_hotkeys!.Bind(_prefs.Shortcut);
            return ex is ArgumentException ? ex.Message : "无法保存设置，请检查磁盘空间和文件权限。";
        }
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
            if (words || original.TechnicalTerms != _prefs.TechnicalTerms)
            {
                _lastLearned = null;
                OfferWord();
                Reformat();
            }
            if (original.Language != _prefs.Language) { await LoadEngineAsync(); return; }
        }
        RenderIdle();
    }

    private void OnWindowKey(object sender, KeyEventArgs e)
    {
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
        else _overlay.Begin();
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
