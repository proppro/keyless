using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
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
    private readonly bool _useDevice;
    private readonly Func<QwenRealtime, CancellationToken, Task> _verify;
    private readonly Func<DoubaoSpeech, CancellationToken, Task> _verifySeed;
    private readonly RightControl _control;
    private readonly DispatcherTimer _toastTimer = new() { Interval = TimeSpan.FromSeconds(4) };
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
        Func<QwenRealtime, CancellationToken, Task>? verify = null,
        Func<DoubaoSpeech, CancellationToken, Task>? verifySeed = null)
    {
        var preferences = _preferences = new PreferencesStore(Path.Combine(root, "settings.json"));
        var statistics = _statistics = new DictationStatsStore(Path.Combine(root, "dictation-days.json"));
        var startup = Task.Run(() =>
        {
            // No WPF objects on this worker. Parse the two local snapshots while
            // the dispatcher is constructing the main view.
            var options = preferences.Load(out bool locked);
            if (!File.Exists(Path.Combine(root, "settings.json")))
                options = options with { Capsule = CapsuleStyle.Companion };
            statistics.Load(DateOnly.FromDateTime(DateTime.Now));
            return (options, locked);
        });

        InitializeComponent();
        // WPF often chooses a 16 px ICO frame. Use the largest frame for the in-app mark.
        BrandMark.Source = Icon is BitmapFrame { Decoder: { } decoder }
            ? decoder.Frames.MaxBy(frame => frame.PixelWidth) : Icon;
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
            if (!e.HeightChanged) return;
            bool fullRail = e.NewSize.Height >= 650;
            RailModels.Visibility = fullRail ? Visibility.Visible : Visibility.Collapsed;
            ModelsLabel.Text = fullRail ? "模型" : "模型设置";
            FitExample(e.NewSize.Height);
        };
        DictatePane.SizeChanged += (_, e) =>
        {
            if (!e.HeightChanged || e.NewSize.Height <= 0) return;
            Composer.BeginAnimation(HeightProperty, null);
            Composer.Height = DraftHeight(_expanded);
            FitActivity();
        };
        Week.OpenDate += OpenDay;
        Activated += RefreshDate;
        PreviewMouseDown += DismissRoutes;
        AddHandler(CheckBox.CheckedEvent, new RoutedEventHandler(AnimateSwitch));
        AddHandler(CheckBox.UncheckedEvent, new RoutedEventHandler(AnimateSwitch));
        Deactivated += (_, _) => SetPool(false, false);
        BuildLabel.Text = "Keyless v" + typeof(CloudWindow).Assembly.GetName().Version?.ToString(3);
        _space = new PersonalSpace(root);
        LoadAI();
        _verify = verify ?? ((service, token) => service.VerifyAsync(token));
        _verifySeed = verifySeed ?? ((service, token) => service.VerifyAsync(token));
        (_prefs, _preferencesLocked) = startup.GetAwaiter().GetResult();
        LoadProfile(root);
        _useDevice = input == null;
        _input = input ?? (() => new Microphone(_prefs.Device, 1500));
        _meterTimer.Tick += MeterTick;
        _control = new RightControl(
            startHold: () => _ = BeginAsync(true),
            finish: cancel => { if (_run != null) End(cancel); },
            startHandsFree: () => { if (_run == null) _ = BeginAsync(false, continuous: true); },
            allowCommand: () => _prefs.VoiceCommands && EditorAI != null,
            command: () => _ = BeginAsync(true, command: true),
            press: StartPending,
            abandon: CancelPending);
        _connections = new ConnectionStore(Path.Combine(root, "qwen.dat"));
        _toastTimer.Tick += (_, _) => Notify("");
        _timer.Tick += Tick;
        _capPrevTimer.Tick += CapPreviewTick;
        InstallTheme(_prefs.Theme);

        try
        {
            _connection = _connections.Read();
            _speech = speech ?? _connection?.CreateSpeech();
        }
        catch (Exception ex) when (ConnectionStore.StorageError(ex))
        {
            Warn("无法读取保存的密钥，请重新连接。");
        }

        InitProviders(root);
        InitV2Engine(root);
        SelectPage("Dictate");
        Idle();
        if (_prefs.StartExpanded && _speech != null) SetExpanded(true, false);
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        var handle = new WindowInteropHelper(this).Handle;
        ApplyWindowChromeAttributes(handle, _prefs.Theme == AppTheme.Dark);

        if (!_shell) return;
        HwndSource.FromHwnd(handle)?.AddHook(AudioDeviceChanged);
        _hotkeys = new Hotkeys(handle);
        _hotkeys.Cancel += () => End(true);
        _hotkeys.Learn += RememberFocusedSelection;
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
            _overlay.Friend.Fill = FriendArt;
            _overlay.ApplyAppearance(_prefs.Capsule, _prefs.CapsuleTone);
            _overlay.Cancel += () => End(true);
            _overlay.Finish += () => End(false);
            _overlay.Open += () =>
            {
                Restore();
                Notify(_overlay.NoticeMessage);
            };
            return _overlay;
        }
    }

    private nint AudioDeviceChanged(nint hwnd, int message, nint code, nint data, ref bool handled)
    {
        // Device arrival/removal or resume can invalidate a previously opened default endpoint.
        if ((message == 0x0219 && code == 7 || message == 0x0218 && code == 18) && _prepared != null)
        {
            ReleasePrepared();
            PrepareCapture();
        }
        return 0;
    }

    private void Arm()
    {
        if (!_shell || _hotkeys == null || _exiting || _speech == null) return;
        PrepareCapture();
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
        // Register low-conflict Remember hotkey gracefully; never block dictation if unavailable.
        _hotkeys.SetLearn(true);
        if (!_control.Enable(new WindowInteropHelper(this).Handle)) Notify("快捷键不可用，请点击伙伴试说。");
    }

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

        if (WindowState == WindowState.Minimized)
        {
            StopTest();
            CloseModelDropdown();
            Arm();
        }
    }

    private AppTheme _dayTheme = AppTheme.Light;

    internal void ApplyTheme(AppTheme theme)
    {
        InstallTheme(theme);
        RefreshCapsuleCards();
        SyncPlanUI();
        SyncQwenSettingsPanel();
    }

    private void InstallTheme(AppTheme theme)
    {
        bool dark = theme == AppTheme.Dark;
        if (!dark) _dayTheme = theme;
        string targetUri = $"pack://application:,,,/Keyless;component/Theme{theme}.xaml";
        var dictionaries = Application.Current?.Resources.MergedDictionaries;
        if (dictionaries != null && !dictionaries.Any(d => d.Source?.OriginalString.EndsWith(
            $"Theme{theme}.xaml", StringComparison.OrdinalIgnoreCase) == true))
        {
            for (int i = dictionaries.Count - 1; i >= 0; i--)
            {
                var src = dictionaries[i].Source?.OriginalString ?? "";
                if (src.Contains("ThemeLight.xaml", StringComparison.OrdinalIgnoreCase) ||
                    src.Contains("ThemeWarm.xaml", StringComparison.OrdinalIgnoreCase) ||
                    src.Contains("ThemeDark.xaml", StringComparison.OrdinalIgnoreCase))
                {
                    dictionaries.RemoveAt(i);
                }
            }
            dictionaries.Add(new ResourceDictionary { Source = new Uri(targetUri, UriKind.Absolute) });
        }
        SyncThemeIcon(dark);
        var hwnd = new WindowInteropHelper(this).Handle;
        ApplyWindowChromeAttributes(hwnd, dark);
    }

    private void SyncThemeIcon(bool dark)
    {
        if (OptionsHost.Child == null) return;
        Options.MoonIcon.Visibility = dark ? Visibility.Collapsed : Visibility.Visible;
        Options.SunIcon.Visibility = dark ? Visibility.Visible : Visibility.Collapsed;
        Options.ThemeButton.ToolTip = dark ? "切换白天模式" : "切换黑夜模式";
    }

    private void ToggleThemeClick(object sender, RoutedEventArgs e)
    {
        SetTheme(_prefs.Theme == AppTheme.Dark ? _dayTheme : AppTheme.Dark);
    }

    private void SetTheme(AppTheme next)
    {
        if (next == _prefs.Theme) return;
        var error = SavePreferences(_prefs with { Theme = next });
        if (error == null) ApplyTheme(next);
        Notify(error ?? "");
    }

    private void NavClick(object sender, RoutedEventArgs e)
    {
        if (Busy) { SyncNavRadios(); return; }
        if (sender is not RadioButton { Tag: string page }) return;
        SelectPage(page == "Book" ? "Lexicon" : page, page == "Book" ? "Book" : page == "Lexicon" ? "Chat" : "Input");
    }

    internal void SelectPage(string page, string section = "Input")
    {
        if (_run != null) return;
        VisitPage(page, section);
        ModeList.IsOpen = false;
        if (page is "Settings" or "Capsule" or "PlanAccount")
        {
            PresentSettings(page, section);
            return;
        }
        bool switchSpace = (_activePage == "Personal") != (page == "Personal");
        if (page == "Personal" && switchSpace) _workspacePage = _activePage;
        if (InSettings)
        {
            _openingPage = true;
            try { HideSettings(); } finally { _openingPage = false; }
        }
        _activePage = page;
        if (switchSpace) ShowSpace(page == "Personal");
        StatsHost.Visibility = page == "Stats" ? Visibility.Visible : Visibility.Collapsed;
        if (page == "Stats") { RefreshActivity(); ShowStatistics(); }
        // The draft stays in the same grid cell. Preserve its layout when
        // another workspace page is visible, including the editor scroll offset.
        DictatePane.Visibility = page == "Dictate" ? Visibility.Visible : Visibility.Hidden;
        LexiconPane.Visibility = page == "Lexicon" ? Visibility.Visible : Visibility.Collapsed;
        Modes.Visibility = page == "Dictate" ? Visibility.Visible : Visibility.Collapsed;
        CloseModelDropdown();
        SyncNavRadios();

        if (AnimateSpace && !switchSpace) FadeIn(MainContent);
        if (page == "Lexicon") SetLexiconSub(section == "Input" ? Library.LexBookView.Visibility == Visibility.Visible ? "Book" : "Chat" : section);
        else Arm();
    }

    private void SyncNavRadios()
    {
        NavStats.IsChecked = _activePage == "Stats";
        NavDictate.IsChecked = _activePage == "Dictate";
        NavLexicon.IsChecked = _activePage == "Lexicon" && Library.LexChatView.Visibility == Visibility.Visible;
        NavBook.IsChecked = _activePage == "Lexicon" && Library.LexBookView.Visibility == Visibility.Visible;
    }

    private void StatusBadgeClick(object sender, RoutedEventArgs e)
    {
        if (Busy) return;
        OpenSettings("Doubao");
    }

    private void Idle()
    {
        SyncOptions();
        SyncConnectionBadge();
        Routes.IsEnabled = TopNav.IsEnabled = Modes.IsEnabled = StatusBadge.IsEnabled = true;
        Result.Visibility = _hasResult ? Visibility.Visible : Visibility.Collapsed;
        Mic.ToolTip = _speech == null ? "先选择语音识别模型" : "点击试说，或按住设定的听写键说话";
        AutomationProperties.SetName(Mic, "开始听写");
        CloseButton.ToolTip = _speech == null ? "退出" : "收至托盘";
        AutomationProperties.SetName(CloseButton, (string)CloseButton.ToolTip);
        Arm();
    }

    private void SyncConnectionBadge()
    {
        RefreshPool();
        bool speechReady = _speech != null;
        StatusBadge.Visibility = !speechReady && _run == null ? Visibility.Visible : Visibility.Collapsed;
        StatusBadgeText.Text = "选择识别模型";
        HomeTitle.Text = speechReady ? "语音草稿" : "首次听写";
        ShortcutHint.Visibility = speechReady ? Visibility.Visible : Visibility.Collapsed;
        SyncQwenSettingsPanel();
    }

    private void SyncQwenSettingsPanel()
    {
        if (ModelPicker.Child == null) return;
        bool connected = _connection != null;
        Models.QwenDot.Fill = (Brush)FindResource(connected ? "OkBrush" : "RecBrush");
        Models.QwenStateText.Foreground = (Brush)FindResource(connected ? "OkBrush" : "RecBrush");
        Models.QwenStateText.Text = connected ? "" : "未连接";
        Models.QwenStateText.Visibility = connected ? Visibility.Collapsed : Visibility.Visible;
        Models.QwenHeaderRow.ToolTip = connected && !string.IsNullOrEmpty(_connection?.Workspace)
            ? $"已连接 · {_connection.Workspace}" : null;
        Models.QwenEditToggle.Visibility = connected ? Visibility.Visible : Visibility.Collapsed;
        Models.DisconnectBtn.Visibility = connected && Models.DisconnectConfirmPanel.Visibility != Visibility.Visible
            ? Visibility.Visible : Visibility.Collapsed;
        Models.StoredHint.Visibility = _connection != null && Models.SpeechKey.Password.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (!connected)
        {
            Models.QwenEditorPanel.Visibility = Visibility.Visible;
            Models.DisconnectConfirmPanel.Visibility = Visibility.Collapsed;
        }
        if (string.IsNullOrEmpty(Models.Workspace.Text) && _connection?.Workspace is { Length: > 0 } ws)
            Models.Workspace.Text = ws;
        Models.WorkspacePlaceholder.Visibility = Models.Workspace.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        Models.SpeechKeyPlaceholder.Visibility = Models.SpeechKey.Password.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ToggleQwenEditClick(object sender, RoutedEventArgs e)
    {
        Models.QwenEditorPanel.Visibility = Models.QwenEditorPanel.Visibility == Visibility.Visible
            ? Visibility.Collapsed : Visibility.Visible;
        if (Models.QwenEditorPanel.Visibility == Visibility.Visible)
        {
            Models.Workspace.Text = _connection?.Workspace ?? "";
            Models.SpeechKey.Clear();
            Warn("");
            SyncQwenSettingsPanel();
            Models.SpeechKey.Focus();
        }
    }

    private void SpeechKeyChanged(object sender, RoutedEventArgs e)
    {
        Models.SpeechKeyPlaceholder.Visibility = Models.SpeechKey.Password.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        Models.StoredHint.Visibility = _connection != null && Models.SpeechKey.Password.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void WorkspaceChanged(object sender, TextChangedEventArgs e) =>
        Models.WorkspacePlaceholder.Visibility = Models.Workspace.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;

    private void Notify(string information)
    {
        if (_exiting) return;
        _toastTimer.Stop();
        SettingsNotice.Text = information;
        SettingsToast.Visibility = information.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        Notice.Text = information;
        Toast.Visibility = information.Length == 0 || InSettings ? Visibility.Collapsed : Visibility.Visible;
        if (information.Length > 0) _toastTimer.Start();
    }

    private void DismissToast(object sender, MouseButtonEventArgs e) => Notify("");

    private void SyncOptions()
    {
        RawMode.IsChecked = _prefs.Mode == DictationMode.Original;
        SmartMode.IsChecked = _prefs.Mode == DictationMode.Smart;
        FormatMode.IsChecked = _prefs.Mode == DictationMode.Structured;
        if (OptionsHost.Child != null)
        {
            Options.SettingRaw.IsChecked = _prefs.Mode == DictationMode.Original;
            Options.SettingSmart.IsChecked = _prefs.Mode == DictationMode.Smart;
            Options.SettingLong.IsChecked = _prefs.Mode == DictationMode.Structured;
            Options.FormattingOptions.IsEnabled = _prefs.Mode != DictationMode.Original;
            Options.CommandMode.IsChecked = _prefs.VoiceCommands;
            Options.DirectMode.IsChecked = _prefs.InsertAtCursor;
            Options.PasteMode.IsChecked = _prefs.UsePaste;
            Options.PasteMode.IsEnabled = _prefs.InsertAtCursor;
            SyncV2ReferenceControls();
        }
        HoldHint.Text = _prefs.InsertAtCursor ? "在光标处听写" : "预览听写";
        SyncDeskOptions();
        SyncDeliveryLabel();
        SyncLexiconStyleChips();
    }

    internal void ShowSetup()
    {
        if (Busy) return;
        OpenSettings("Speech");
        Models.QwenEditorPanel.Visibility = Visibility.Visible;
        Models.SpeechKey.Clear();
        Models.Workspace.Text = _connection?.Workspace ?? "";
        Warn("");
        SyncQwenSettingsPanel();
        Models.SpeechKey.Focus();
    }

    private void HelpClick(object sender, RoutedEventArgs e)
    {
        try { Process.Start(new ProcessStartInfo("https://help.aliyun.com/zh/model-studio/get-api-key") { UseShellExecute = true }); }
        catch { Warn("请在阿里云百炼控制台创建 API Key。"); }
    }

    private string? _modelWarning;

    private void Warn(string warning)
    {
        _modelWarning = warning;
        if (ModelPicker.Child == null) return;
        Models.Warning.Text = warning;
        Models.Warning.Visibility = warning.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    private async void SubmitClick(object sender, RoutedEventArgs e) => await VerifyAndSaveAsync();

    internal async Task VerifyAndSaveAsync()
    {
        if (Busy) return;
        string workspace = Models.Workspace.Text.Trim();
        string key = Models.SpeechKey.Password.Trim();
        if (key.Length == 0 && _connection != null)
        {
            if (_connection.Workspace != workspace) { Warn("切换业务空间时请重新输入密钥。"); return; }
            key = _connection.SpeechKey;
        }
        if (key.Length == 0) { Warn("请输入千问 API Key。"); Models.SpeechKey.Focus(); return; }
        var next = new Connection { Workspace = workspace, SpeechKey = key };
        QwenRealtime service;
        try { service = next.CreateSpeech(); }
        catch (ArgumentException ex) { Warn(ex.Message); return; }

        using var check = _checking = new CancellationTokenSource();
        Warn("");
        Models.Submit.IsEnabled = Models.SpeechKey.IsEnabled = Models.Workspace.IsEnabled = false;
        Models.Submit.Content = "连接中…";
        try
        {
            await _verify(service, check.Token);
            check.Token.ThrowIfCancellationRequested();
            _connections.Write(next);
            _connection = next;
            (_speech as OfflineSpeech)?.Dispose();
            _speech = service;
            if (_providers.Offline || _providers.Speech.Length > 0) SaveProviders(_providers with { PreferQwen = true, Offline = false });
            Models.SpeechKey.Clear();
            if (_prefs.StartExpanded) SetExpanded(true, false);
            Models.QwenEditorPanel.Visibility = Visibility.Collapsed;
            HideSettings();
            Notify("千问语音已连接");
            Idle();
        }
        catch (OperationCanceledException) { }
        catch (OnlineSpeechException ex) { Warn(ex.Message); }
        catch (Exception ex) when (ConnectionStore.StorageError(ex)) { Warn("无法加密保存，请检查 Windows 账户权限。"); }
        catch (Exception) { Warn("连接失败，请检查网络和百炼配置。"); }
        finally
        {
            _checking = null;
            Models.Submit.Content = "连接千问";
            Models.Submit.IsEnabled = Models.SpeechKey.IsEnabled = Models.Workspace.IsEnabled = true;
            SyncConnectionBadge();
        }
    }

    private void AskDisconnectClick(object sender, RoutedEventArgs e)
    {
        if (Busy) return;
        Models.DisconnectBtn.Visibility = Visibility.Collapsed;
        Models.DisconnectConfirmPanel.Visibility = Visibility.Visible;
    }

    private void CancelDisconnectClick(object sender, RoutedEventArgs e)
    {
        Models.DisconnectConfirmPanel.Visibility = Visibility.Collapsed;
        SyncQwenSettingsPanel();
    }

    private void ConfirmDisconnectClick(object sender, RoutedEventArgs e)
    {
        if (Busy) return;
        _control.Dispose();
        try
        {
            _connections.Write(null);
            ReleasePrepared();
            InputTarget.StopFocusNotifications();
            _connection = null;
            if (_speech is QwenRealtime) _speech = null;
            _tray?.Dispose();
            _tray = null;
            ClearDraft();
            Models.SpeechKey.Clear();
            Models.Workspace.Clear();
            Models.DisconnectConfirmPanel.Visibility = Visibility.Collapsed;
            SyncConnectionBadge();
            if (_providers.Speech.Length > 0) SaveProviders(_providers with { PreferQwen = false });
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
            bool changedDevice = _prefs.Device != next.Device || _prefs.PrepareInput != next.PrepareInput;
            _prefs = next;
            if (changedDevice) { ReleasePrepared(); PrepareCapture(); }
            _writing = null;
            return null;
        }
        catch (Exception ex) when (ConnectionStore.StorageError(ex)) { return "无法保存设置。"; }
        finally { SyncOptions(); }
    }

    private void SwitchDelivery(object sender, RoutedEventArgs e) =>
        Notify(SavePreferences(_prefs with { InsertAtCursor = Options.DirectMode.IsChecked == true }) ?? "");

    private void SwitchPaste(object sender, RoutedEventArgs e)
    {
        if (Busy) return;
        Notify(SavePreferences(_prefs with { UsePaste = Options.PasteMode.IsChecked == true }) ?? "");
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
        if (e.Key == Key.K && Keyboard.Modifiers == ModifierKeys.Control)
        {
            if (Finder.IsVisible) HideFinder(); else OpenFinder(this, e);
            e.Handled = true;
            return;
        }
        if (Finder.IsVisible)
        {
            FinderKey(e);
            return;
        }
        if (e.Key == Key.System && e.SystemKey is Key.Left or Key.Right && Keyboard.Modifiers == ModifierKeys.Alt)
        {
            StepPage(e.SystemKey == Key.Left ? -1 : 1);
            e.Handled = true;
            return;
        }
        if (ModelCard.IsVisible && e.Key == Key.Escape)
        {
            SetPool(false, false);
            e.Handled = true;
            return;
        }
        if (InSettings && e.Key == Key.Escape)
        {
            e.Handled = true;
            if (DeviceSection.Child != null && AudioOptions.Devices.IsDropDownOpen) AudioOptions.Devices.IsDropDownOpen = false;
            else if (ModelPicker.Child != null && Models.ModelDropdownPopup.IsOpen) CloseModelDropdown();
            else if (SettingsSearch.Text.Length > 0) SettingsSearch.Clear();
            else if (_settingsPage == "PlanAccount" && !Busy) OpenSettings("Plan");
            else HideSettings();
            return;
        }
        if (e.Key == Key.OemComma && Keyboard.Modifiers == ModifierKeys.Control && !Busy)
        {
            if (!InSettings) SelectPage("Settings");
            if (SidebarTitle.Visibility == Visibility.Collapsed) ToggleSidebar(SidebarButton, e);
            SettingsSearch.Focus();
            e.Handled = true;
            return;
        }
        if (e.Key == Key.B && Keyboard.Modifiers == ModifierKeys.Control && !Busy && !e.IsRepeat)
        {
            ToggleSidebar(SidebarButton, e);
            e.Handled = true;
            return;
        }
        if (e.Key != Key.Escape) return;
        e.Handled = true;
        if (ModeList.IsOpen) { ModeList.IsOpen = false; return; }
        if (ModelPicker.Child != null && Models.ModelDropdownPopup.IsOpen) { CloseModelDropdown(); return; }
        if (_editing != null) _editing.Cancel();
        else if (_checking != null) _checking.Cancel();
        else if (_planBusy != null) return;
        else if (_run != null) End(true);
        else if (_activePage == "Personal") SelectPage(_workspacePage);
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
        ClearCredentials();
        if (LexiconPane.Child != null) Library.BackupPassword.Clear();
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
            ReleasePrepared();
            _download?.Cancel();
            (_speech as OfflineSpeech)?.Dispose();
            _watch?.Cancel();
            StopUsageSync();
            _toastTimer.Stop();
            _timer.Stop();
            End(true);
            _control.Dispose();
            _hotkeys?.Dispose();
            if (_shell) InputTarget.StopFocusNotifications();
            _overlay?.Close();
            _tray?.Dispose();
        }
        if (e.Cancel) HideSettings();
        base.OnClosing(e);
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(nint hwnd, int attr, ref int attrValue, int attrSize);
}
