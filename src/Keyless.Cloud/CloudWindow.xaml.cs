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
    private readonly DictationStatsStore _statistics;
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
    private bool _warmingOverlay;
    private string _activePage = "Dictate";
    private bool Busy => _run != null || _checking != null || _editing != null || _planBusy != null || _chatBusy != null || _exiting;

    internal CloudWindow(string root, bool shell, Func<IAudioInput>? input = null, ISpeechApi? speech = null,
        Func<QwenRealtime, CancellationToken, Task>? verify = null)
    {
        InitializeComponent();
        _shell = shell;
        _editorReady = true;
        if (shell)
        {
            Width = Math.Min(Width, SystemParameters.WorkArea.Width);
            Height = Math.Min(Height, SystemParameters.WorkArea.Height);
        }
        SizeChanged += (_, e) =>
        {
            if (WindowState == WindowState.Maximized) FitWorkArea();
            if (e.WidthChanged) SizeSidebar();
        };
        DictatePane.SizeChanged += (_, e) =>
        {
            if (!_expanded || !e.HeightChanged || e.NewSize.Height <= 0) return;
            Composer.BeginAnimation(HeightProperty, null);
            Composer.Height = Math.Max(180, e.NewSize.Height - 48);
        };
        BuildLabel.Text = "Keyless v" + typeof(CloudWindow).Assembly.GetName().Version?.ToString(3);
        _space = new PersonalSpace(root);
        LoadAI();
        _verify = verify ?? ((service, token) => service.VerifyAsync(token));
        _statistics = new DictationStatsStore(Path.Combine(root, "dictation-days.json"));
        _preferences = new PreferencesStore(Path.Combine(root, "settings.json"));
        _prefs = _preferences.Load(out _preferencesLocked);
        _input = input ?? (() => new Microphone(_prefs.Device, 250));
        _meterTimer.Tick += MeterTick;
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
        if (_prefs.StartExpanded && _speech != null) SetExpanded(true, false);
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

    private void ApplyWindowChromeAttributes(nint hwnd, bool dark)
    {
        if (hwnd == 0) return;
        if (HwndSource.FromHwnd(hwnd)?.CompositionTarget is { } surface && FindResource("BgSolidBrush") is SolidColorBrush fill)
            surface.BackgroundColor = fill.Color;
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
        if (_overlay == null && !_warmingOverlay)
        {
            _warmingOverlay = true;
            Dispatcher.InvokeAsync(() =>
            {
                _warmingOverlay = false;
                if (!_exiting && _speech != null && _overlay == null)
                    new WindowInteropHelper(Overlay).EnsureHandle();
            }, DispatcherPriority.ContextIdle);
        }
        _tray ??= new TrayIcon(new WindowInteropHelper(this).Handle, Restore, Quit);
        if (!_control.Enable(new WindowInteropHelper(this).Handle)) Notify("快捷键不可用，请点击声纹试说。");
    }

    private void SyncAmbientTimer() =>
        _ambientTimer.IsEnabled = _shell && !_prefs.ReduceMotion && SystemParameters.ClientAreaAnimation && !_exiting && Home.IsVisible && WindowState != WindowState.Minimized;

    // WindowChrome extends the maximized client into Windows' off-screen resize frame.
    // Inset only the part that is actually clipped, including on secondary monitors.
    private void FitWorkArea()
    {
        if (WindowState != WindowState.Maximized)
        {
            WindowBody.Margin = default;
            return;
        }
        var handle = new WindowInteropHelper(this).Handle;
        if (handle == 0 || OverlayWindow.WorkArea(handle) is not { } work) return;
        var origin = PointToScreen(default);
        var corner = PointToScreen(new Point(ActualWidth, ActualHeight));
        double scale = VisualTreeHelper.GetDpi(this).DpiScaleX;
        double Edge(double pixels) => Math.Clamp(pixels / scale, 0, 24);
        WindowBody.Margin = new Thickness(Edge(work.Left - origin.X), Edge(work.Top - origin.Y),
            Edge(corner.X - work.Right), Edge(corner.Y - work.Bottom));
    }

    protected override void OnStateChanged(EventArgs e)
    {
        base.OnStateChanged(e);
        FitWorkArea();
        bool maximized = WindowState == WindowState.Maximized;
        WindowGlyph.Data = Geometry.Parse(maximized
            ? "M1.5,3.5 H9.5 V11.5 H1.5 Z M3.5,3.5 V1.5 H11.5 V9.5 H9.5"
            : "M1.5,1.5 H11.5 V11.5 H1.5 Z");
        string action = maximized ? "还原" : "最大化";
        MaximizeButton.ToolTip = action;
        AutomationProperties.SetName(MaximizeButton, action);
        SyncAmbientTimer();
        if (WindowState == WindowState.Minimized)
        {
            StopTest();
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
        if (sender is not RadioButton { Tag: string page }) return;
        SelectPage(page == "Book" ? "Lexicon" : page);
        if (page is "Book" or "Lexicon") SetLexiconSub(page == "Book" ? "Book" : "Chat");
    }

    internal void SelectPage(string page, string section = "Input")
    {
        if (_run != null) return;
        StopTest();
        ModeList.IsOpen = false;
        if (!InSettings) _returnPage = _activePage;
        _activePage = page;
        TopNav.Visibility = InSettings ? Visibility.Collapsed : Visibility.Visible;
        SettingsNav.Visibility = InSettings ? Visibility.Visible : Visibility.Collapsed;
        if (!InSettings) SettingsSearch.Clear();
        SizeSidebar();
        StatsPane.Visibility = page == "Stats" ? Visibility.Visible : Visibility.Collapsed;
        if (page == "Stats") ShowStatistics();
        DictatePane.Visibility = page == "Dictate" ? Visibility.Visible : Visibility.Collapsed;
        LexiconPane.Visibility = page == "Lexicon" ? Visibility.Visible : Visibility.Collapsed;
        CapsulePane.Visibility = page == "Capsule" ? Visibility.Visible : Visibility.Collapsed;
        SettingsPane.Visibility = page == "Settings" ? Visibility.Visible : Visibility.Collapsed;
        PlanAccountPane.Visibility = page == "PlanAccount" ? Visibility.Visible : Visibility.Collapsed;
        Modes.Visibility = page == "Dictate" ? Visibility.Visible : Visibility.Collapsed;
        CloseModelDropdown();
        SyncNavRadios();

        if (page == "Settings") DisplaySection(section);
        else if (InSettings) SelectCurrentTab();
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
        NavStats.IsChecked = _activePage == "Stats";
        NavDictate.IsChecked = _activePage == "Dictate";
        NavLexicon.IsChecked = _activePage == "Lexicon" && LexChatView.Visibility == Visibility.Visible;
        NavBook.IsChecked = _activePage == "Lexicon" && LexBookView.Visibility == Visibility.Visible;
        NavSettings.IsChecked = _activePage is "Settings" or "PlanAccount" or "Capsule";
    }

    private void StatusBadgeClick(object sender, RoutedEventArgs e)
    {
        if (Busy) return;
        OpenSettings("Speech");
        QwenEditorPanel.Visibility = Visibility.Visible;
        if (_speech == null) SpeechKey.Focus();
    }

    private void Idle()
    {
        SyncOptions();
        SyncConnectionBadge();
        TopNav.IsEnabled = Modes.IsEnabled = StatusBadge.IsEnabled = true;
        Result.Visibility = _hasResult ? Visibility.Visible : Visibility.Collapsed;
        Mic.ToolTip = _speech == null ? "请先在设置中连接千问语音" : "点击试说，或按住设定的听写键说话";
        AutomationProperties.SetName(Mic, "开始听写");
        CloseButton.ToolTip = _speech == null ? "退出" : "收至托盘";
        AutomationProperties.SetName(CloseButton, (string)CloseButton.ToolTip);
        Arm();
    }

    private void SyncConnectionBadge()
    {
        bool qwenReady = _speech != null;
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
        HoldHint.Text = _prefs.InsertAtCursor ? "说话" : "仅预览";
        SyncDeskOptions();
        SyncLexiconStyleChips();
    }

    internal void ShowSetup()
    {
        if (Busy) return;
        OpenSettings("Speech");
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
            if (_prefs.StartExpanded) SetExpanded(true, false);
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
        Notify(SavePreferences(_prefs with { InsertAtCursor = DirectMode.IsChecked == true }) ?? "");

    private void SwitchPaste(object sender, RoutedEventArgs e)
    {
        if (Busy) return;
        Notify(SavePreferences(_prefs with { UsePaste = PasteMode.IsChecked == true }) ?? "");
    }

    private void Display(string text)
    {
        _hasResult = true;
        _updatingDraft = true;
        _original = text;
        _revert = text;
        RevertBtn.Visibility = Visibility.Collapsed;
        Editor.IsUndoEnabled = false;
        Editor.Text = text;
        Editor.IsUndoEnabled = true;
        Editor.ScrollToHome();
        _updatingDraft = false;
        SetExpanded(true, false);
    }

    private void Edited(object sender, TextChangedEventArgs e)
    {
        if (!_editorReady) return;
        _hasResult = Editor.Text.Length != 0;
        DraftHint.Visibility = _hasResult ? Visibility.Collapsed : Visibility.Visible;
        Result.Visibility = _hasResult ? Visibility.Visible : Visibility.Collapsed;
        if (!_hasResult) ArrangeStrip.Visibility = Visibility.Collapsed;
        if (!_updatingDraft && !_expanded && Editor.LineCount > 1) SetExpanded(true);
    }

    private void ClearDraft()
    {
        SetExpanded(false);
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
            Notify("已复制");
            return true;
        }
        catch (Exception) { Notify("剪贴板正忙，请重试。"); return false; }
    }

    internal void Restore()
    {
        if (_exiting) return;
        if (_run == null) _overlay?.Dismiss();
        if (!IsVisible) Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
    }

    private void KeyPressed(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.OemComma && Keyboard.Modifiers == ModifierKeys.Control && !Busy)
        {
            if (!InSettings) SelectPage("Settings");
            SettingsSearch.Focus();
            e.Handled = true;
            return;
        }
        if (e.Key == Key.B && Keyboard.Modifiers == ModifierKeys.Control && !InSettings && !Busy && !e.IsRepeat)
        {
            ToggleSidebar(SidebarButton, e);
            e.Handled = true;
            return;
        }
        if (e.Key != Key.Escape) return;
        e.Handled = true;
        if (ModeList.IsOpen) { ModeList.IsOpen = false; return; }
        if (ModelDropdownPopup.IsOpen) { CloseModelDropdown(); return; }
        if (_editing != null) _editing.Cancel();
        else if (_checking != null) _checking.Cancel();
        else if (_planBusy != null) return;
        else if (_run != null) End(true);
        else if (InSettings && SettingsSearch.Text.Length > 0) SettingsSearch.Clear();
        else if (_activePage == "PlanAccount") OpenSettings("Plan");
        else if (InSettings) SelectPage(_returnPage);
        else if (_activePage != "Dictate") SelectPage("Dictate");
        else if (_expanded) SetExpanded(false);
        else if (_shell) Close();
    }

    private void MinimizeApp(object sender, RoutedEventArgs e) => SystemCommands.MinimizeWindow(this);
    private void HideApp(object sender, RoutedEventArgs e) => Close();
    private void Quit()
    {
        if (_exiting) return;
        _exiting = true;
        Close();
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        StopTest();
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
