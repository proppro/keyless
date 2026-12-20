using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Keyless.App.Audio;
using Keyless.App.Native;
using Keyless.Core;

namespace Keyless.App;

public partial class CloudWindow : Window
{
    private readonly bool _shell;
    private readonly ConnectionStore _connections;
    private readonly PreferencesStore _preferences;
    private readonly Func<IAudioInput> _input;
    private readonly Func<QwenRealtime, CancellationToken, Task> _verify;
    private readonly RightControl _control;
    private readonly DispatcherTimer _toastTimer = new() { Interval = TimeSpan.FromSeconds(4) };
    private readonly bool _preferencesLocked;
    private Preferences _prefs;
    private Writing? _writing;
    private Connection? _connection;
    private ISpeechApi? _speech;
    private CancellationTokenSource? _checking;
    private bool _exiting, _modal, _hasResult;
    private string _original = "";
    private Hotkeys? _hotkeys;
    private TrayIcon? _tray;
    private OverlayWindow? _overlay;
    private bool Busy => _run != null || _modal || _checking != null || _editing != null || _exiting;

    internal CloudWindow(string root, bool shell, Func<IAudioInput>? input = null, ISpeechApi? speech = null,
        Func<QwenRealtime, CancellationToken, Task>? verify = null)
    {
        InitializeComponent();
        _shell = shell;
        BuildLabel.Text = "Keyless  " + typeof(CloudWindow).Assembly.GetName().Version?.ToString(3);
        _space = new PersonalSpace(root);
        LoadAI();
        _input = input ?? (() => new Microphone("", 250));
        _verify = verify ?? ((service, token) => service.VerifyAsync(token));
        _preferences = new PreferencesStore(Path.Combine(root, "settings.json"));
        _prefs = _preferences.Load(out _preferencesLocked);
        _control = new RightControl(() => _ = BeginAsync(true), cancel =>
        {
            if (_run?.Held == true) End(cancel);
        }, ToggleContinuous, () => _prefs.VoiceCommands && _ai != null, () => _ = BeginAsync(true, command: true));
        // A dedicated key file prevents treating a different provider's credential as a Qwen key.
        _connections = new ConnectionStore(Path.Combine(root, "qwen.dat"));
        _toastTimer.Tick += (_, _) => Notify("");
        _timer.Tick += Tick;
        try
        {
            _connection = _connections.Read();
            _speech = speech ?? _connection?.CreateSpeech();
        }
        catch (Exception ex) when (ConnectionStore.StorageError(ex))
        {
            ShowSetup();
            Warn("无法读取保存的密钥，请重新连接。");
            return;
        }
        if (_speech == null) ShowSetup();
        else Idle();
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        if (!_shell) return;
        var handle = new WindowInteropHelper(this).Handle;
        _hotkeys = new Hotkeys(handle);
        _hotkeys.Cancel += () => End(true);
        Arm();
    }

    protected override void OnContentRendered(EventArgs e)
    {
        base.OnContentRendered(e);
        if (Setup.IsVisible) SpeechKey.Focus();
    }

    private OverlayWindow Overlay
    {
        get
        {
            if (_overlay != null) return _overlay;
            _overlay = new OverlayWindow();
            _overlay.Cancel += () => End(true);
            _overlay.Finish += () => End(false);
            _overlay.Open += Restore;
            return _overlay;
        }
    }

    private void Arm()
    {
        if (!_shell || _hotkeys == null || _exiting || _modal || PreferencesPane.Visibility == Visibility.Visible || _speech == null || Setup.Visibility == Visibility.Visible) return;
        _tray ??= new TrayIcon(new WindowInteropHelper(this).Handle, Restore, Quit);
        if (!_control.Enable(new WindowInteropHelper(this).Handle)) Notify("右 Ctrl 不可用，请点麦克风试说。");
    }

    private void Idle()
    {
        HidePreferences();
        SyncOptions();
        Settings.IsEnabled = PlanSetup.IsEnabled = Modes.IsEnabled = true;
        ShortcutHint.Visibility = PlanSetup.Visibility = Visibility.Visible;
        Settings.Visibility = MicIcon.Visibility = HoldHint.Visibility = Visibility.Visible;
        Setup.Visibility = Help.Visibility = Back.Visibility = Visibility.Collapsed;
        Signal.Update(null);
        Mic.Background = (Brush)FindResource("ButtonFill");
        BusyIcon.Visibility = StopIcon.Visibility = Status.Visibility = Cancel.Visibility = Visibility.Collapsed;
        Result.Visibility = _hasResult ? Visibility.Visible : Visibility.Collapsed;
        Home.Visibility = _hasResult ? Visibility.Collapsed : Visibility.Visible;
        Mic.ToolTip = "点击试说，再点一次结束";
        AutomationProperties.SetName(Mic, "开始听写");
        CloseButton.ToolTip = "收至托盘";
        AutomationProperties.SetName(CloseButton, "收至托盘");
        Arm();
    }

    private void Notify(string information)
    {
        _toastTimer.Stop();
        Notice.Text = information;
        Toast.Visibility = information.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        if (information.Length > 0) _toastTimer.Start();
    }

    private void DismissToast(object sender, MouseButtonEventArgs e) => Notify("");

    private void SyncOptions()
    {
        RawMode.IsChecked = _prefs.Mode == DictationMode.Original;
        SmartMode.IsChecked = _prefs.Mode == DictationMode.Smart;
        FormatMode.IsChecked = _prefs.Mode == DictationMode.Structured;
        Simplify.IsChecked = _prefs.SimplifySpeech;
        Grouping.IsChecked = _prefs.GroupLists;
        Paragraphs.IsChecked = _prefs.SplitParagraphs;
        CommandMode.IsChecked = _prefs.VoiceCommands;
        DirectMode.IsChecked = _prefs.InsertAtCursor;
        PasteMode.IsChecked = _prefs.UsePaste;
        PasteMode.IsEnabled = _prefs.InsertAtCursor;
        ShortcutHint.Text = _prefs.InsertAtCursor ? "松开后输入到光标处，双击右 Ctrl 连续听写" : "仅预览已开启，文字会留在 Keyless";
        PlanState.Content = _ai == null ? "连接" : "管理账户";
        PlanLabel.Text = _ai == null ? "连接 ChatGPT" : "ChatGPT 已连接";
        PlanDot.Fill = _ai == null ? (Brush)FindResource("Muted") : (Brush)FindResource("Success");
    }

    private void HidePreferences()
    {
        PreferencesPane.Visibility = Done.Visibility = Visibility.Collapsed;
        Brand.Text = "Keyless";
    }

    private void MenuClick(object sender, RoutedEventArgs e) => ShowPreferences(false);
    private void OpenRules(object sender, RoutedEventArgs e) => ShowPreferences(true);
    private void CloseSettings(object sender, RoutedEventArgs e) => Idle();

    internal void ShowPreferences(bool rules)
    {
        if (Busy) return;
        _control.Dispose();
        _overlay?.Dismiss();
        Notify("");
        Settings.Visibility = Home.Visibility = Result.Visibility = PlanSetup.Visibility = Visibility.Collapsed;
        Brand.Text = "设置";
        Done.Visibility = PreferencesPane.Visibility = Visibility.Visible;
        SyncOptions();
        var page = rules ? RulesPage : InputPage;
        page.IsChecked = true;
        page.Focus();
    }

    private void ChangeRule(object sender, RoutedEventArgs e)
    {
        if (Busy) return;
        Notify(SavePreferences(_prefs with
        {
            SimplifySpeech = Simplify.IsChecked == true,
            GroupLists = Grouping.IsChecked == true,
            SplitParagraphs = Paragraphs.IsChecked == true
        }) ?? "");
    }

    private void Connect(object sender, RoutedEventArgs e) => ShowSetup();

    internal void ShowSetup()
    {
        if (Busy) return;
        _control.Dispose();
        _overlay?.Dismiss();
        Notify("");
        HidePreferences();
        SyncOptions();
        Warn("");
        SpeechKey.Clear();
        Workspace.Text = _connection?.Workspace ?? "";
        Settings.Visibility = Home.Visibility = Result.Visibility = Visibility.Collapsed;
        Setup.Visibility = Help.Visibility = PlanSetup.Visibility = Visibility.Visible;
        Back.Visibility = StoredHint.Visibility = _connection == null ? Visibility.Collapsed : Visibility.Visible;
        CloseButton.ToolTip = _speech == null ? "退出" : "收至托盘";
        AutomationProperties.SetName(CloseButton, (string)CloseButton.ToolTip);
        SpeechKey.Focus();
    }

    private void HelpClick(object sender, RoutedEventArgs e)
    {
        try
        {
            Process.Start(new ProcessStartInfo("https://help.aliyun.com/zh/model-studio/get-api-key") { UseShellExecute = true });
        }
        catch (Exception) { Warn("请在阿里云百炼控制台创建 API Key。"); }
    }

    private void Warn(string warning)
    {
        Warning.Text = warning;
        Privacy.Visibility = warning.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        Warning.Visibility = warning.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    private async void SubmitClick(object sender, RoutedEventArgs e) => await VerifyAndSaveAsync();

    internal async Task VerifyAndSaveAsync()
    {
        if (Busy || !Setup.IsVisible) return;
        string workspace = Workspace.Text.Trim();
        string key = SpeechKey.Password.Trim();
        if (key.Length == 0 && _connection != null)
        {
            if (_connection.Workspace != workspace)
            {
                Warn("切换业务空间时请重新输入密钥。");
                return;
            }
            key = _connection.SpeechKey;
        }
        if (key.Length == 0) { Warn("请输入千问 API Key。"); SpeechKey.Focus(); return; }
        var next = new Connection { Workspace = workspace, SpeechKey = key };
        QwenRealtime service;
        try { service = next.CreateSpeech(); }
        catch (ArgumentException ex) { Warn(ex.Message); return; }

        using var check = _checking = new CancellationTokenSource();
        Warn("");
        Submit.IsEnabled = SpeechKey.IsEnabled = Workspace.IsEnabled = false;
        Submit.Content = "连接中…";
        try
        {
            await _verify(service, check.Token);
            check.Token.ThrowIfCancellationRequested();
            _connections.Write(next);
            _connection = next;
            _speech = service;
            SpeechKey.Clear();
            Idle();
        }
        catch (OperationCanceledException) { }
        catch (OnlineSpeechException ex) { Warn(ex.Message); }
        catch (Exception ex) when (ConnectionStore.StorageError(ex)) { Warn("无法加密保存，请检查 Windows 账户权限。"); }
        catch (Exception) { Warn("连接失败，请检查网络和百炼配置。"); }
        finally
        {
            _checking = null;
            Submit.Content = "验证并连接";
            Submit.IsEnabled = SpeechKey.IsEnabled = Workspace.IsEnabled = true;
        }
    }

    private void BackClick(object sender, RoutedEventArgs e) => BackToDictation();
    private void BackToDictation()
    {
        _checking?.Cancel();
        SpeechKey.Clear();
        if (_speech != null) Idle();
    }

    private void Disconnect(object sender, RoutedEventArgs e)
    {
        if (Busy) return;
        _modal = true;
        _control.Dispose();
        try
        {
            if (MessageBox.Show(this, "从这台电脑删除本版保存的千问密钥？", "Keyless",
                MessageBoxButton.OKCancel, MessageBoxImage.Question, MessageBoxResult.Cancel) != MessageBoxResult.OK) return;
            _connections.Write(null);
            InputTarget.StopFocusNotifications();
            _connection = null;
            _speech = null;
            _tray?.Dispose();
            _tray = null;
            ClearDraft();
        }
        catch (Exception ex) when (ConnectionStore.StorageError(ex)) { Notify("无法删除密钥，请检查账户权限。"); }
        finally { _modal = false; Arm(); }
        if (_speech == null) ShowSetup();
    }

    private string? SavePreferences(Preferences next)
    {
        if (_preferencesLocked) { SyncOptions(); return "原有设置不可读，未覆盖。"; }
        try
        {
            _preferences.Save(next);
            _prefs = next;
            _writing = null;
            return null;
        }
        catch (Exception ex) when (ConnectionStore.StorageError(ex)) { return "无法保存设置。"; }
        finally { SyncOptions(); }
    }

    private void SwitchDelivery(object sender, RoutedEventArgs e) =>
        Notify(SavePreferences(_prefs with { InsertAtCursor = !_prefs.InsertAtCursor }) ?? "");

    private void SwitchPaste(object sender, RoutedEventArgs e)
    {
        if (Busy) return;
        Notify(SavePreferences(_prefs with { UsePaste = !_prefs.UsePaste }) ?? "");
    }

    private void Words(object sender, RoutedEventArgs e)
    {
        if (Busy) return;
        _modal = true;
        _control.Dispose();
        _overlay?.Dismiss();
        try
        {
            var dialog = new WordsWindow(_prefs.Words, words => SavePreferences(_prefs.WithWords(words))) { Owner = this };
            dialog.ShowDialog();
        }
        finally { _modal = false; Arm(); }
    }

    private void Teach(object sender, RoutedEventArgs e)
    {
        if (Busy) return;
        _modal = true;
        _control.Dispose();
        _overlay?.Dismiss();
        try
        {
            bool learnEdit = sender == Coach && _hasResult;
            var dialog = new TeachingWindow(_prefs, SavePreferences,
                learnEdit ? _original : "", learnEdit ? Editor.Text : "") { Owner = this };
            dialog.ShowDialog();
        }
        finally { _modal = false; Arm(); }
    }

    private void Display(string text)
    {
        _hasResult = true;
        ResultTitle.Text = _prefs.Mode switch
        {
            DictationMode.Original => "听写结果  ·  原文",
            DictationMode.Structured => "听写结果  ·  深度排版",
            _ => "听写结果  ·  自动整理"
        };
        _original = text;
        _revert = text;
        Editor.IsUndoEnabled = false;
        Editor.Text = text;
        Editor.IsUndoEnabled = true;
        Editor.ScrollToHome();
        CopyLabel.Text = "复制";
    }

    private void Edited(object sender, TextChangedEventArgs e)
    {
        if (CopyLabel != null) CopyLabel.Text = "复制";
    }

    private void ClearDraft()
    {
        _hasResult = false;
        _original = _revert = "";
        Editor.IsUndoEnabled = false;
        Editor.Clear();
        Editor.IsUndoEnabled = true;
        _overlay?.Dismiss();
    }

    private void ClearResult(object sender, RoutedEventArgs e)
    {
        ClearDraft();
        Idle();
    }

    private void CopyText(object sender, RoutedEventArgs e) => CopyDraft();
    private bool CopyDraft()
    {
        if (Busy || string.IsNullOrWhiteSpace(Editor.Text)) return false;
        try
        {
            Clipboard.SetText(Editor.Text, TextDataFormat.UnicodeText);
            CopyLabel.Text = "已复制";
            return true;
        }
        catch (Exception) { Notify("剪贴板正忙，请重试。"); return false; }
    }

    internal void Restore()
    {
        if (_exiting || _modal) return;
        _overlay?.Dismiss();
        if (!IsVisible) Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
    }

    private void KeyPressed(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape) return;
        e.Handled = true;
        if (_editing != null) _editing.Cancel();
        else if (_run != null) End(true);
        else if (PreferencesPane.IsVisible) Idle();
        else if (Setup.IsVisible && (_speech != null || _checking != null)) BackToDictation();
        else if (_shell) Close();
    }

    private void HideApp(object sender, RoutedEventArgs e) => Close();
    private void ExitApp(object sender, RoutedEventArgs e) => Quit();
    private void Quit()
    {
        if (_exiting || _modal) return;
        _exiting = true;
        Close();
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        _checking?.Cancel();
        _editing?.Cancel();
        SpeechKey.Clear();
        if (_shell && !_exiting && _speech != null && _tray?.Available == true)
        {
            e.Cancel = true;
            if (_run != null) End(true);
            else if (PreferencesPane.IsVisible) Idle();
            else if (Setup.IsVisible) BackToDictation();
            Hide();
        }
        else
        {
            _exiting = true;
            _toastTimer.Stop();
            _timer.Stop();
            End(true);
            _control.Dispose();
            _hotkeys?.Dispose();
            if (_shell) InputTarget.StopFocusNotifications();
            _overlay?.Close();
            _tray?.Dispose();
        }
        base.OnClosing(e);
    }
}
