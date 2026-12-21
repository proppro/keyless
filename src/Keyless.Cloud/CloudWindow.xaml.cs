using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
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
    private readonly DispatcherTimer _ambientTimer = new() { Interval = TimeSpan.FromMilliseconds(45) };
    private readonly bool _preferencesLocked;
    private Preferences _prefs;
    private Writing? _writing;
    private Connection? _connection;
    private ISpeechApi? _speech;
    private CancellationTokenSource? _checking;
    private bool _exiting, _hasResult;
    private string _original = "";
    private Hotkeys? _hotkeys;
    private TrayIcon? _tray;
    private OverlayWindow? _overlay;
    private string _activePage = "Dictate";
    private bool Busy => _run != null || _checking != null || _editing != null || _planBusy != null || _chatBusy != null || _exiting;

    internal CloudWindow(string root, bool shell, Func<IAudioInput>? input = null, ISpeechApi? speech = null,
        Func<QwenRealtime, CancellationToken, Task>? verify = null)
    {
        InitializeComponent();
        _shell = shell;
        BuildLabel.Text = "Keyless v" + typeof(CloudWindow).Assembly.GetName().Version?.ToString(3);
        _space = new PersonalSpace(root);
        LoadAI();
        _input = input ?? (() => new Microphone("", 250));
        _verify = verify ?? ((service, token) => service.VerifyAsync(token));
        _preferences = new PreferencesStore(Path.Combine(root, "settings.json"));
        _prefs = _preferences.Load(out _preferencesLocked) with
        {
            SimplifySpeech = true,
            GroupLists = true,
            SplitParagraphs = true
        };
        _control = new RightControl(() => _ = BeginAsync(true), cancel =>
        {
            if (_run?.Held == true) End(cancel);
        }, ToggleContinuous, () => _prefs.VoiceCommands && _ai != null, () => _ = BeginAsync(true, command: true));
        _connections = new ConnectionStore(Path.Combine(root, "qwen.dat"));
        _toastTimer.Tick += (_, _) => Notify("");
        _timer.Tick += Tick;
        _capPrevTimer.Tick += CapPreviewTick;
        Home.IsVisibleChanged += (_, _) => SyncAmbientTimer();
        _ambientTimer.Tick += (_, _) =>
        {
            if (IsVisible && WindowState != WindowState.Minimized && _activePage == "Dictate" && Home.IsVisible && _run == null && SystemParameters.ClientAreaAnimation)
                SilkWave.AdvanceIdle();
        };

        ApplyTheme(_prefs.Theme);

        try
        {
            _connection = _connections.Read();
            _speech = speech ?? _connection?.CreateSpeech();
        }
        catch (Exception ex) when (ConnectionStore.StorageError(ex))
        {
            Warn("无法读取保存的密钥，请重新连接。");
        }

        QwenEditorPanel.Visibility = _speech == null ? Visibility.Visible : Visibility.Collapsed;
        InitLexicon();
        InitCapsulePage();
        SyncOptions();
        SyncPlanUI();
        SelectPage("Dictate");
        Idle();
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        var handle = new WindowInteropHelper(this).Handle;
        ApplyWindowChromeAttributes(handle, _prefs.Theme == AppTheme.Dark);
        SyncAmbientTimer();
        if (!_shell) return;
        _hotkeys = new Hotkeys(handle);
        _hotkeys.Cancel += () => End(true);
        Arm();
    }

    private static void ApplyWindowChromeAttributes(nint hwnd, bool dark)
    {
        if (hwnd == 0) return;
        try
        {
            int corner = 2; // DWMWCP_ROUND
            DwmSetWindowAttribute(hwnd, 33, ref corner, sizeof(int));
            int darkVal = dark ? 1 : 0;
            DwmSetWindowAttribute(hwnd, 20, ref darkVal, sizeof(int));
        }
        catch { }
    }

    private OverlayWindow Overlay
    {
        get
        {
            if (_overlay != null) return _overlay;
            _overlay = new OverlayWindow();
            _overlay.ApplyAppearance(_prefs.Capsule, _prefs.CapsuleTone);
            _overlay.Cancel += () => End(true);
            _overlay.Finish += () => End(false);
            _overlay.Open += Restore;
            _overlay.Copy += () => { if (CopyDraft()) _overlay.ShowDone("已复制"); else Restore(); };
            return _overlay;
        }
    }

    private void Arm()
    {
        if (!_shell || _hotkeys == null || _exiting || _speech == null) return;
        _tray ??= new TrayIcon(new WindowInteropHelper(this).Handle, Restore, Quit);
        if (!_control.Enable(new WindowInteropHelper(this).Handle)) Notify("右 Ctrl 不可用，请点击 Ctrl 键试说。");
    }

    private void SyncAmbientTimer() =>
        _ambientTimer.IsEnabled = _shell && !_exiting && Home.IsVisible && WindowState != WindowState.Minimized;

    protected override void OnStateChanged(EventArgs e)
    {
        base.OnStateChanged(e);
        SyncAmbientTimer();
        if (WindowState == WindowState.Minimized)
        {
            CloseModelDropdown();
            Arm();
        }
    }

    internal void ApplyTheme(AppTheme theme)
    {
        bool dark = theme == AppTheme.Dark;
        string targetUri = dark ? "pack://application:,,,/Keyless;component/ThemeDark.xaml"
            : "pack://application:,,,/Keyless;component/ThemeLight.xaml";
        var dictionaries = Application.Current?.Resources.MergedDictionaries;
        if (dictionaries != null)
        {
            for (int i = dictionaries.Count - 1; i >= 0; i--)
            {
                var src = dictionaries[i].Source?.OriginalString ?? "";
                if (src.Contains("ThemeLight.xaml", StringComparison.OrdinalIgnoreCase) ||
                    src.Contains("ThemeDark.xaml", StringComparison.OrdinalIgnoreCase))
                {
                    dictionaries.RemoveAt(i);
                }
            }
            dictionaries.Add(new ResourceDictionary { Source = new Uri(targetUri, UriKind.Absolute) });
        }
        MoonIcon.Visibility = dark ? Visibility.Collapsed : Visibility.Visible;
        SunIcon.Visibility = dark ? Visibility.Visible : Visibility.Collapsed;
        ThemeButton.ToolTip = dark ? "切换白天模式" : "切换黑夜模式";
        SilkWave.SetTheme(dark);
        var hwnd = new WindowInteropHelper(this).Handle;
        ApplyWindowChromeAttributes(hwnd, dark);
        RefreshCapsuleCards();
        _renderedBook = null; // Rows use brushes from the current theme.
        RefreshLexiconList();
        SyncPlanUI();
        SyncConnectionBadge();
    }

    private void ToggleThemeClick(object sender, RoutedEventArgs e)
    {
        var next = _prefs.Theme == AppTheme.Light ? AppTheme.Dark : AppTheme.Light;
        ApplyTheme(next);
        Notify(SavePreferences(_prefs with { Theme = next }) ?? "");
    }

    private void NavClick(object sender, RoutedEventArgs e)
    {
        if (Busy) { SyncNavRadios(); return; }
        if (sender is RadioButton { Tag: string page }) SelectPage(page);
    }

    internal void SelectPage(string page)
    {
        if (_run != null) return;
        _activePage = page;
        DictatePane.Visibility = page == "Dictate" ? Visibility.Visible : Visibility.Collapsed;
        LexiconPane.Visibility = page == "Lexicon" ? Visibility.Visible : Visibility.Collapsed;
        CapsulePane.Visibility = page == "Capsule" ? Visibility.Visible : Visibility.Collapsed;
        SettingsPane.Visibility = page == "Settings" ? Visibility.Visible : Visibility.Collapsed;
        PlanAccountPane.Visibility = page == "PlanAccount" ? Visibility.Visible : Visibility.Collapsed;
        Modes.Visibility = page == "Dictate" ? Visibility.Visible : Visibility.Collapsed;
        CloseModelDropdown();
        SyncNavRadios();

        if (page == "Capsule") StartCapsulePreview();
        else StopCapsulePreview();

        if (page == "Lexicon")
        {
            RefreshLexiconList();
        }
        else if (page is "Settings" or "PlanAccount")
        {
            _overlay?.Dismiss();
            SyncQwenSettingsPanel();
            SyncPlanUI();
            SyncOptions();
            Arm();
        }
        else
        {
            Arm();
        }
    }

    private void SyncNavRadios()
    {
        NavDictate.IsChecked = _activePage == "Dictate";
        NavLexicon.IsChecked = _activePage == "Lexicon";
        NavCapsule.IsChecked = _activePage == "Capsule";
        NavSettings.IsChecked = _activePage is "Settings" or "PlanAccount";
    }

    private void StatusBadgeClick(object sender, RoutedEventArgs e)
    {
        if (Busy) return;
        SelectPage("Settings");
        QwenEditorPanel.Visibility = Visibility.Visible;
        if (_speech == null) SpeechKey.Focus();
    }

    private void Idle()
    {
        SyncOptions();
        SyncConnectionBadge();
        TopNav.IsEnabled = Modes.IsEnabled = StatusBadge.IsEnabled = true;
        MicIcon.Visibility = HoldHintRow.Visibility = Visibility.Visible;
        BusyIcon.Visibility = StopIcon.Visibility = LiveStatusStrip.Visibility = Cancel.Visibility = KeyTimer.Visibility = Visibility.Collapsed;
        KeyDepressTransform.Y = 0;
        KeyLedBar.SetResourceReference(Border.BackgroundProperty, "KeyLedIdleBrush");
        KeySubLabel.Text = "RIGHT · HOLD";
        SilkWave.Update(null);
        OpenDraftBtn.Visibility = _hasResult ? Visibility.Visible : Visibility.Collapsed;
        Result.Visibility = _hasResult ? Visibility.Visible : Visibility.Collapsed;
        Home.Visibility = _hasResult ? Visibility.Collapsed : Visibility.Visible;
        Mic.ToolTip = _speech == null ? "请先在设置中连接千问语音" : "点击试说或按住右 Ctrl 说话";
        AutomationProperties.SetName(Mic, "开始听写");
        CloseButton.ToolTip = _speech == null ? "退出" : "收至托盘";
        AutomationProperties.SetName(CloseButton, (string)CloseButton.ToolTip);
        Arm();
    }

    private void SyncConnectionBadge()
    {
        bool qwenReady = _speech != null;
        // Show clean red "未连接" badge on first run / disconnected; hide when connected so Scheme 02 canvas stays pristine!
        StatusBadge.Visibility = !qwenReady && _run == null ? Visibility.Visible : Visibility.Collapsed;
        StatusBadgeText.Text = qwenReady ? "已连接" : "未连接";
        SyncQwenSettingsPanel();
    }

    private void SyncQwenSettingsPanel()
    {
        bool connected = _speech != null;
        QwenDot.Fill = (Brush)FindResource(connected ? "OkBrush" : "RecBrush");
        QwenStateText.Foreground = (Brush)FindResource(connected ? "OkBrush" : "RecBrush");
        QwenStateText.Text = connected ? "" : "未连接";
        QwenStateText.Visibility = connected ? Visibility.Collapsed : Visibility.Visible;
        QwenHeaderRow.ToolTip = connected && !string.IsNullOrEmpty(_connection?.Workspace)
            ? $"已连接 · {_connection.Workspace}" : null;
        QwenEditToggle.Visibility = connected ? Visibility.Visible : Visibility.Collapsed;
        DisconnectBtn.Visibility = connected && DisconnectConfirmPanel.Visibility != Visibility.Visible
            ? Visibility.Visible : Visibility.Collapsed;
        StoredHint.Visibility = _connection != null && SpeechKey.Password.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (!connected)
        {
            QwenEditorPanel.Visibility = Visibility.Visible;
            DisconnectConfirmPanel.Visibility = Visibility.Collapsed;
        }
        if (string.IsNullOrEmpty(Workspace.Text) && _connection?.Workspace is { Length: > 0 } ws)
            Workspace.Text = ws;
        WorkspacePlaceholder.Visibility = Workspace.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        SpeechKeyPlaceholder.Visibility = SpeechKey.Password.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ToggleQwenEditClick(object sender, RoutedEventArgs e)
    {
        QwenEditorPanel.Visibility = QwenEditorPanel.Visibility == Visibility.Visible
            ? Visibility.Collapsed : Visibility.Visible;
        if (QwenEditorPanel.Visibility == Visibility.Visible)
        {
            Workspace.Text = _connection?.Workspace ?? "";
            SpeechKey.Clear();
            Warn("");
            SyncQwenSettingsPanel();
            SpeechKey.Focus();
        }
    }

    private void SpeechKeyChanged(object sender, RoutedEventArgs e)
    {
        SpeechKeyPlaceholder.Visibility = SpeechKey.Password.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        StoredHint.Visibility = _connection != null && SpeechKey.Password.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void WorkspaceChanged(object sender, TextChangedEventArgs e) =>
        WorkspacePlaceholder.Visibility = Workspace.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;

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
        CommandMode.IsChecked = _prefs.VoiceCommands;
        DirectMode.IsChecked = _prefs.InsertAtCursor;
        PasteMode.IsChecked = _prefs.UsePaste;
        PasteMode.IsEnabled = _prefs.InsertAtCursor;
        HoldHint.Text = _prefs.InsertAtCursor ? "说话 · 双击连续" : "说话 · 仅预览";
        SyncLexiconStyleChips();
    }

    internal void ShowSetup()
    {
        if (Busy) return;
        SelectPage("Settings");
        QwenEditorPanel.Visibility = Visibility.Visible;
        SpeechKey.Clear();
        Workspace.Text = _connection?.Workspace ?? "";
        Warn("");
        SyncQwenSettingsPanel();
        SpeechKey.Focus();
    }

    private void HelpClick(object sender, RoutedEventArgs e)
    {
        try { Process.Start(new ProcessStartInfo("https://help.aliyun.com/zh/model-studio/get-api-key") { UseShellExecute = true }); }
        catch { Warn("请在阿里云百炼控制台创建 API Key。"); }
    }

    private void Warn(string warning)
    {
        Warning.Text = warning;
        Warning.Visibility = warning.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    private async void SubmitClick(object sender, RoutedEventArgs e) => await VerifyAndSaveAsync();

    internal async Task VerifyAndSaveAsync()
    {
        if (Busy) return;
        string workspace = Workspace.Text.Trim();
        string key = SpeechKey.Password.Trim();
        if (key.Length == 0 && _connection != null)
        {
            if (_connection.Workspace != workspace) { Warn("切换业务空间时请重新输入密钥。"); return; }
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
            QwenEditorPanel.Visibility = Visibility.Collapsed;
            Notify("千问语音已连接");
            SelectPage("Dictate");
            Idle();
        }
        catch (OperationCanceledException) { }
        catch (OnlineSpeechException ex) { Warn(ex.Message); }
        catch (Exception ex) when (ConnectionStore.StorageError(ex)) { Warn("无法加密保存，请检查 Windows 账户权限。"); }
        catch (Exception) { Warn("连接失败，请检查网络和百炼配置。"); }
        finally
        {
            _checking = null;
            Submit.Content = "连接千问";
            Submit.IsEnabled = SpeechKey.IsEnabled = Workspace.IsEnabled = true;
            SyncConnectionBadge();
        }
    }

    private void AskDisconnectClick(object sender, RoutedEventArgs e)
    {
        if (Busy) return;
        DisconnectBtn.Visibility = Visibility.Collapsed;
        DisconnectConfirmPanel.Visibility = Visibility.Visible;
    }

    private void CancelDisconnectClick(object sender, RoutedEventArgs e)
    {
        DisconnectConfirmPanel.Visibility = Visibility.Collapsed;
        SyncQwenSettingsPanel();
    }

    private void ConfirmDisconnectClick(object sender, RoutedEventArgs e)
    {
        if (Busy) return;
        _control.Dispose();
        try
        {
            _connections.Write(null);
            InputTarget.StopFocusNotifications();
            _connection = null;
            _speech = null;
            _tray?.Dispose();
            _tray = null;
            ClearDraft();
            SpeechKey.Clear();
            Workspace.Clear();
            DisconnectConfirmPanel.Visibility = Visibility.Collapsed;
            SyncConnectionBadge();
            Notify("已断开千问并清除本机密钥");
        }
        catch (Exception ex) when (ConnectionStore.StorageError(ex)) { Notify("无法删除密钥，请检查账户权限。"); }
    }

    private string? SavePreferences(Preferences next)
    {
        if (_preferencesLocked) { SyncOptions(); return "原有设置不可读，未覆盖。"; }
        var normalized = next with { SimplifySpeech = true, GroupLists = true, SplitParagraphs = true };
        try
        {
            _preferences.Save(normalized);
            _prefs = normalized;
            _writing = null;
            return null;
        }
        catch (Exception ex) when (ConnectionStore.StorageError(ex)) { return "无法保存设置。"; }
        finally { SyncOptions(); }
    }

    private void SwitchDelivery(object sender, RoutedEventArgs e) =>
        Notify(SavePreferences(_prefs with { InsertAtCursor = DirectMode.IsChecked == true }) ?? "");

    private void SwitchPaste(object sender, RoutedEventArgs e)
    {
        if (Busy) return;
        Notify(SavePreferences(_prefs with { UsePaste = PasteMode.IsChecked == true }) ?? "");
    }

    private void OpenDraftClick(object sender, RoutedEventArgs e)
    {
        if (!_hasResult) return;
        Home.Visibility = Visibility.Collapsed;
        Result.Visibility = Visibility.Visible;
    }

    private void Display(string text)
    {
        _hasResult = true;
        UpdateResultTitle(text.Length);
        _original = text;
        _revert = text;
        RevertBtn.Visibility = Visibility.Collapsed;
        Editor.IsUndoEnabled = false;
        Editor.Text = text;
        Editor.IsUndoEnabled = true;
        Editor.ScrollToHome();
        CopyLabel.Text = "复制";
    }

    private void UpdateResultTitle(int chars)
    {
        string mode = _prefs.Mode switch
        {
            DictationMode.Original => "原文",
            DictationMode.Structured => "深度排版",
            _ => "智能纠错"
        };
        ResultTitle.Text = $"{mode} · {chars} 字";
    }

    private void Edited(object sender, TextChangedEventArgs e)
    {
        if (CopyLabel != null) CopyLabel.Text = "复制";
        if (ResultTitle != null && _hasResult) UpdateResultTitle(Editor.Text.Length);
    }

    private void ClearDraft()
    {
        _hasResult = false;
        _original = _revert = "";
        Editor.IsUndoEnabled = false;
        Editor.Clear();
        Editor.IsUndoEnabled = true;
        RevertBtn.Visibility = Visibility.Collapsed;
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
            CopyLabel.Text = "已复制 ✓";
            return true;
        }
        catch (Exception) { Notify("剪贴板正忙，请重试。"); return false; }
    }

    internal void Restore()
    {
        if (_exiting) return;
        _overlay?.Dismiss();
        if (!IsVisible) Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
    }

    private void KeyPressed(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape) return;
        e.Handled = true;
        if (ModelDropdownPopup.IsOpen) { CloseModelDropdown(); return; }
        if (_editing != null) _editing.Cancel();
        else if (_run != null) End(true);
        else if (_activePage == "PlanAccount") SelectPage("Settings");
        else if (_activePage != "Dictate") SelectPage("Dictate");
        else if (_shell) Close();
    }

    private void MinimizeApp(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    private void HideApp(object sender, RoutedEventArgs e) => Close();
    private void Quit()
    {
        if (_exiting) return;
        _exiting = true;
        Close();
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        _checking?.Cancel();
        _editing?.Cancel();
        _planBusy?.Cancel();
        _chatBusy?.Cancel();
        StopCapsulePreview();
        CloseModelDropdown();
        SpeechKey.Clear();
        BackupPassword.Clear();
        if (_shell && !_exiting && _speech != null && _tray?.Available == true)
        {
            e.Cancel = true;
            if (_run != null) End(true);
            else if (_activePage != "Dictate") SelectPage("Dictate");
            Hide();
        }
        else
        {
            _exiting = true;
            _watch?.Cancel();
            _ambientTimer.Stop();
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

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(nint hwnd, int attr, ref int attrValue, int attrSize);
}
