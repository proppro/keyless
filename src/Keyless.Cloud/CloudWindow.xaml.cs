using System.ComponentModel;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Keyless.App.Audio;
using Keyless.App.Native;
using Keyless.Core;
using Forms = System.Windows.Forms;

namespace Keyless.App;

public partial class CloudWindow : Window
{
    private readonly bool _shell;
    private readonly ConnectionStore _connections;
    private readonly PreferencesStore _preferences;
    private readonly LibraryStore _library;
    private readonly Func<IAudioInput> _input;
    private readonly RightControl _control;
    private readonly OverlayWindow _overlay = new();
    private readonly DispatcherTimer _toastTimer = new() { Interval = TimeSpan.FromSeconds(5) };
    private readonly bool _libraryLocked;
    private readonly bool _preferencesLocked;
    private Connection? _connection;
    private bool _persisted;
    private ISpeechApi? _speech;
    private OnlinePolish? _polish;
    private PersonalLibrary _book = new();
    private Preferences _prefs;
    private Writing _writing;
    private bool _exiting, _modal;
    private Hotkeys? _hotkeys;
    private Forms.NotifyIcon? _tray;
    private System.Drawing.Icon? _icon;
    private string? _raw;
    private Scene _scene;
    private WritingStyle _style;
    private CancellationTokenSource? _polishing;
    private bool Busy => _run != null || _modal || _polishing != null || _exiting;

    internal CloudWindow(string root, bool shell, Func<IAudioInput>? input = null, ISpeechApi? speech = null)
    {
        InitializeComponent();
        _shell = shell;
        _input = input ?? (() => new Microphone("", 250));
        _control = new RightControl(() => _ = BeginAsync(true), cancel =>
        {
            if (_run?.Held == true) End(cancel);
        });
        _preferences = new PreferencesStore(Path.Combine(root, "settings.json"));
        _prefs = _preferences.Load(out _preferencesLocked);
        _writing = new Writing(_prefs.Words, _prefs.TechnicalTerms);
        _library = new LibraryStore(_preferences.LibraryPath, ConnectionStore.Protect, ConnectionStore.Unprotect);
        _connections = new ConnectionStore(Path.Combine(root, "api.dat"));
        _toastTimer.Tick += (_, _) => Notify("");
        _timer.Tick += Tick;
        _overlay.Cancel += () => End(true);
        _overlay.Finish += () => End(false);
        _overlay.Open += Restore;
        _overlay.Copy += () => { if (CopyDraft()) _overlay.ShowDone("已复制"); else Restore(); };
        try { _book = _library.Load(); }
        catch (Exception ex) when (ConnectionStore.StorageError(ex))
        {
            _libraryLocked = true;
            Notify("个人记录无法解密，已暂停读写。");
        }
        try
        {
            _connection = _connections.Read();
            _persisted = _connection != null;
            _speech = speech ?? _connection?.CreateSpeech();
            _polish = _connection?.CreatePolish();
        }
        catch (Exception ex) when (ConnectionStore.StorageError(ex))
        {
            _persisted = true;
            Notify("无法读取密钥，请重新连接。");
        }
        Idle();
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        if (!_shell) return;
        _hotkeys = new Hotkeys(new WindowInteropHelper(this).Handle);
        _hotkeys.Cancel += () => End(true);
        using var stream = Application.GetResourceStream(new Uri("pack://application:,,,/Keyless;component/Assets/Keyless.ico")).Stream;
        _icon = new System.Drawing.Icon(stream, 32, 32);
        var menu = new Forms.ContextMenuStrip();
        menu.Items.Add("打开 Keyless", null, (_, _) => Restore());
        menu.Items.Add("语音服务", null, (_, _) => { Restore(); ShowConnection(); });
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add("退出", null, (_, _) => Quit());
        _tray = new Forms.NotifyIcon { Icon = _icon, Visible = true, Text = "Keyless", ContextMenuStrip = menu };
        _tray.MouseClick += (_, args) => { if (args.Button == Forms.MouseButtons.Left) Restore(); };
        Arm();
    }

    private void Arm()
    {
        _control.Dispose();
        if (_shell && _speech != null && !_exiting && !_modal) _control.Enable();
        if (_tray != null) _tray.Text = _speech == null ? "Keyless · 未连接" : "Keyless · 按住右 Ctrl 说话";
    }

    private void Idle()
    {
        Settings.IsEnabled = true;
        Signal.Update(null);
        Mic.Background = (Brush)FindResource("ButtonFill");
        MicIcon.Visibility = Visibility.Visible;
        BusyIcon.Visibility = StopIcon.Visibility = Status.Visibility = Cancel.Visibility = Visibility.Collapsed;
        Setup.Visibility = _speech == null ? Visibility.Visible : Visibility.Collapsed;
        HoldHint.Visibility = _speech != null ? Visibility.Visible : Visibility.Collapsed;
        Result.Visibility = _raw != null ? Visibility.Visible : Visibility.Collapsed;
        Home.Visibility = _raw == null ? Visibility.Visible : Visibility.Collapsed;
        Mic.ToolTip = _speech == null ? "连接语音服务" : "点击开始听写";
        AutomationProperties.SetName(Mic, (string)Mic.ToolTip);
        Copy.IsEnabled = Actions.IsEnabled = Again.IsEnabled = Editor.IsEnabled = true;
    }

    private void Notify(string information)
    {
        _toastTimer.Stop();
        Notice.Text = information;
        Toast.Visibility = information.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        if (information.Length > 0) _toastTimer.Start();
    }

    private void DismissToast(object sender, MouseButtonEventArgs e) => Notify("");

    private void MenuClick(object sender, RoutedEventArgs e)
    {
        if (Busy) return;
        var button = (Button)sender;
        Natural.IsChecked = _prefs.Style == WritingStyle.Natural;
        Original.IsChecked = _prefs.Style == WritingStyle.Verbatim;
        Chat.IsChecked = _prefs.Style == WritingStyle.Chat;
        ByApp.IsChecked = _prefs.WeChatStyle || _prefs.WordStyle || _prefs.EditorStyle;
        PreviewOnly.IsChecked = !_prefs.InsertAtCursor;
        RememberItem.IsEnabled = _style != WritingStyle.Verbatim && !_libraryLocked;
        PolishItem.Visibility = _polish != null && _style != WritingStyle.Verbatim ? Visibility.Visible : Visibility.Collapsed;
        PolishItem.Header = "发送至 " + _polish?.Name + " 整理…";
        ShowRaw.Header = Raw.IsVisible ? "收起原话" : "显示原话";
        button.ContextMenu.PlacementTarget = button;
        button.ContextMenu.Placement = PlacementMode.Bottom;
        button.ContextMenu.IsOpen = true;
    }

    private bool ShowDialog(Window dialog)
    {
        _modal = true;
        _control.Dispose();
        _overlay.Dismiss();
        try { dialog.Owner = this; return dialog.ShowDialog() == true && !_exiting; }
        finally { _modal = false; Arm(); }
    }

    private void Connect(object sender, RoutedEventArgs e) => ShowConnection();
    private void ShowConnection()
    {
        if (Busy) return;
        var dialog = new ConnectionWindow(_connections, _connection, _persisted);
        if (!ShowDialog(dialog)) return;
        _connection = dialog.Selected;
        _persisted = dialog.Saved;
        _speech = _connection?.CreateSpeech();
        _polish = _connection?.CreatePolish();
        Arm();
        Notify("");
        Idle();
    }

    private string? SavePreferences(Preferences next)
    {
        if (_preferencesLocked) return "原有设置不可读，未覆盖。";
        try
        {
            _preferences.Save(next);
            _prefs = next;
            _writing = new Writing(next.Words, next.TechnicalTerms);
            return null;
        }
        catch (Exception ex) when (ConnectionStore.StorageError(ex)) { return "无法保存偏好设置。"; }
    }

    private void ChangeStyle(object sender, RoutedEventArgs e) =>
        Notify(SavePreferences(_prefs with { Style = sender == Natural ? WritingStyle.Natural :
            sender == Chat ? WritingStyle.Chat : WritingStyle.Verbatim }) ?? "");
    private void SwitchDelivery(object sender, RoutedEventArgs e) =>
        Notify(SavePreferences(_prefs with { InsertAtCursor = !_prefs.InsertAtCursor }) ?? "");
    private void ToggleScene(object sender, RoutedEventArgs e)
    {
        bool enable = ByApp.IsChecked == false;
        Notify(SavePreferences(_prefs with { WeChatStyle = enable, WordStyle = enable, EditorStyle = enable }) ?? "");
    }
    private void Words(object sender, RoutedEventArgs e) => ShowDialog(new SettingsWindow(_prefs, true, SavePreferences));
    private void Memory(object sender, RoutedEventArgs e) => OpenLibrary(false);
    private void History(object sender, RoutedEventArgs e) => OpenLibrary(true);
    private void OpenLibrary(bool history)
    {
        if (_libraryLocked) { Notify("无法读取本机记录，未覆盖原文件。"); return; }
        var dialog = new LibraryWindow(_book, history, SaveBook, _prefs.Style);
        if (ShowDialog(dialog) && dialog.Opened is { } row)
            Display(row.Source, row.Text, row.Scene, row.Style, history ? ReviewReason.None : ReviewReason.Memory);
    }

    private bool SaveBook(PersonalLibrary next)
    {
        if (_libraryLocked) return false;
        if (ReferenceEquals(_book, next)) return true;
        try { _library.Save(next); _book = next; return true; }
        catch (Exception ex) when (ConnectionStore.StorageError(ex)) { return false; }
    }

    private void Remember(object sender, RoutedEventArgs e)
    {
        if (_raw == null || Busy || _libraryLocked || _style == WritingStyle.Verbatim) return;
        if (_raw.Length > PersonalLibrary.PhraseLength || Editor.Text.Length > PersonalLibrary.PhraseLength ||
            !TextDelivery.CanType(_raw) || !TextDelivery.CanType(Editor.Text))
        { Notify("只能记住 512 字以内的单行原话和写法。"); return; }
        var dialog = new PhraseWindow(_book, _scene, _style, _raw, Editor.Text);
        if (!ShowDialog(dialog) || dialog.Updated == null) return;
        if (!SaveBook(dialog.Updated)) { Notify("未能保存个人记忆。"); return; }
        Display(_raw, dialog.Preferred.Text.Trim(), _scene, _style, ReviewReason.Memory);
        Notify("已记住");
    }

    private void Display(string raw, string text, Scene scene, WritingStyle style, ReviewReason review)
    {
        _raw = raw;
        _scene = scene;
        _style = style;
        Editor.IsUndoEnabled = false;
        Editor.Text = text;
        Editor.IsUndoEnabled = true;
        Editor.ScrollToHome();
        Raw.Text = raw;
        Raw.ScrollToHome();
        Raw.Visibility = review == ReviewReason.None ? Visibility.Collapsed : Visibility.Visible;
        Reason.Visibility = Raw.Visibility;
        Reason.Text = review switch
        {
            ReviewReason.Memory => "个人记忆 · 请核对",
            ReviewReason.Online => "在线整理 · 请核对",
            ReviewReason.Correction => "已整理改口 · 请核对",
            ReviewReason.List => "已分成列表 · 请核对",
            _ => ""
        };
        CopyLabel.Text = "复制";
        Idle();
    }
    private void Edited(object sender, TextChangedEventArgs e)
    {
        if (CopyLabel != null) CopyLabel.Text = "复制";
    }
    private void ToggleRaw(object sender, RoutedEventArgs e) =>
        Raw.Visibility = Raw.IsVisible ? Visibility.Collapsed : Visibility.Visible;
    private void ClearResult(object sender, RoutedEventArgs e)
    {
        _raw = null;
        Raw.Clear();
        Editor.IsUndoEnabled = false;
        Editor.Clear();
        Editor.IsUndoEnabled = true;
        _overlay.Dismiss();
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

    private async void PolishManually(object sender, RoutedEventArgs e)
    {
        if (Busy || _raw == null || _polish == null || _style == WritingStyle.Verbatim) return;
        var draft = Editor.Text;
        _modal = true;
        try
        {
            if (MessageBox.Show(this, $"把当前草稿发送给 {_polish.Name} 整理？可能含个人写法。", "Keyless",
                MessageBoxButton.OKCancel, MessageBoxImage.Question, MessageBoxResult.Cancel) != MessageBoxResult.OK) return;
        }
        finally { _modal = false; }
        using var cancel = _polishing = new CancellationTokenSource();
        Settings.IsEnabled = Copy.IsEnabled = Actions.IsEnabled = Again.IsEnabled = Editor.IsEnabled = false;
        Notify("正在整理，按 Esc 取消");
        try
        {
            var result = await _polish.PreviewAsync(new(draft, ReviewReason.None), _style, cancel.Token);
            if (_exiting || cancel.IsCancellationRequested) return;
            if (result.Plan.Review == ReviewReason.Online)
            {
                Display(_raw, result.Plan.Text, _scene, _style, ReviewReason.Online);
                Notify("");
            }
            else Notify(result.Notice ?? "已保留当前草稿。");
        }
        catch (OperationCanceledException) { Notify(""); }
        catch (Exception) { Notify("在线整理失败，已保留草稿。"); }
        finally { _polishing = null; if (!_exiting) Idle(); }
    }

    internal void Restore()
    {
        if (_exiting || _modal) return;
        _overlay.Dismiss();
        if (!IsVisible) Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
    }

    private void KeyPressed(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape) return;
        e.Handled = true;
        if (_run != null) End(true);
        else if (_polishing != null) _polishing.Cancel();
        else if (_shell) Hide();
    }
    private void HideApp(object sender, RoutedEventArgs e) => Close();
    private void ExitApp(object sender, RoutedEventArgs e) => Quit();
    private void Quit() { _exiting = true; Close(); Application.Current.Shutdown(); }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (_shell && !_exiting)
        {
            e.Cancel = true;
            if (_run != null) End(true);
            Hide();
        }
        else
        {
            _exiting = true;
            _toastTimer.Stop();
            _timer.Stop();
            End(true);
            _polishing?.Cancel();
            _control.Dispose();
            _hotkeys?.Dispose();
            _overlay.Close();
            if (_tray != null)
            {
                _tray.Visible = false;
                _tray.ContextMenuStrip?.Dispose();
                _tray.Dispose();
            }
            _icon?.Dispose();
        }
        base.OnClosing(e);
    }
}
