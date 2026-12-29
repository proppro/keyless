using System.Windows;
using System.Windows.Controls;

namespace Keyless.App;

public partial class CloudWindow
{
    // A host owns its single view for the lifetime of this window. Page events are
    // wired once, after the XAML is loaded so defaults never trigger a write.
    internal StatisticsView StatsPane => (StatisticsView)(StatsHost.Child ??= new StatisticsView());

    internal PersonalView Overview => PersonalPane.Child as PersonalView ?? CreateOverview();

    private PersonalView CreateOverview()
    {
        var view = new PersonalView();
        view.InitializeComponent();
        PersonalPane.Child = view;
        view.ProfileShortcut.Click += ProfileClick;
        view.DayChosen += day => { _chosenDay = day; DrawMonth(); };
        view.NextMonth.Click += BrowseMonth;
        view.PrevMonth.Click += BrowseMonth;
        view.BrowseMonth0Button.Click += BrowseMonth;
        view.ProviderStatsButton.Click += ProviderClick;
        view.OpenCollectionBookButton.Click += OpenCollection;
        view.OpenCollectionChatButton.Click += OpenCollection;
        view.DataContext = FriendArt;
        view.MainName.Text = ProfileHeading;
        return view;
    }

    internal LexiconView Library => LexiconPane.Child as LexiconView ?? CreateLibrary();

    private LexiconView CreateLibrary()
    {
        var view = new LexiconView();
        view.InitializeComponent();
        view.DataContext = FriendArt;
        LexiconPane.Child = view;
        view.PeriodCycleBtn.Click += CyclePeriodClick;
        view.SpaceToggleBtn.Click += ToggleSpacingClick;
        view.UndoMemoryBtn.Click += UndoMemoryClick;
        view.BackupToggleBtn.Click += ToggleBackupBarClick;
        view.ExportBackupButton.Click += ExportBackupClick;
        view.ImportBackupButton.Click += ImportBackupClick;
        view.BackupPassword.PasswordChanged += BackupPwdChanged;
        view.UseSampleButton.Click += UseSample;
        view.UseSampleButton2.Click += UseSample;
        view.UseSampleButton3.Click += UseSample;
        view.LocalConfirmBtn.Click += LocalConfirmClick;
        view.LocalCancelButton.Click += LocalCancelClick;
        view.ImportSampleBtn.Click += ImportSampleClick;
        view.ChatSendBtn.Click += ChatSendClick;
        view.ChatInput.PreviewKeyDown += ChatInputKey;
        view.ChatInput.TextChanged += ChatInputChanged;
        view.AutoLearn.Click += ToggleLearning;
        view.ShareLearned.Click += ToggleLearning;
        view.HeardInput.PreviewKeyDown += QuickWordKey;
        view.HeardInput.TextChanged += QuickWordTextChanged;
        view.WrittenInput.PreviewKeyDown += QuickWordKey;
        view.WrittenInput.TextChanged += QuickWordTextChanged;
        view.AddWordBtn.Click += AddWordClick;
        view.BookQuery.TextChanged += FilterBook;
        view.AllWords.Click += FilterBook;
        view.HotOnly.Click += FilterBook;
        view.NotesOnly.Click += FilterBook;
        view.SaveMemoryEditButton.Click += SaveMemoryEditClick;
        view.CancelMemoryEditButton.Click += CancelMemoryEditClick;
        view.LexiconList.AddHandler(Button.ClickEvent, new RoutedEventHandler(EntryClick));
        SyncLexiconStyleChips();
        EnsureChatGreeting();
        return view;
    }

    internal CapsuleView Capsules => CapsulePane.Child as CapsuleView ?? CreateCapsules();

    private CapsuleView CreateCapsules()
    {
        var view = new CapsuleView();
        view.InitializeComponent();
        CapsulePane.Child = view;
        view.CapPrevActive.Click += CapPrevStateClick;
        view.CapPrevSilent.Click += CapPrevStateClick;
        view.PreviewDesktopButton.Click += PreviewDesktopClick;
        view.CapColorWhiteBtn.Click += SelectCapsuleColor;
        view.CapColorBlackBtn.Click += SelectCapsuleColor;
        view.CapFriend.Click += SelectCapsuleStyle;
        view.CapStyle01Btn.Click += SelectCapsuleStyle;
        view.CapStyle02Btn.Click += SelectCapsuleStyle;
        view.CapStyle06Btn.Click += SelectCapsuleStyle;
        view.CapStyle08Btn.Click += SelectCapsuleStyle;
        view.DataContext = view.PreviewFriend.Fill = FriendArt;
        RefreshCapsuleCards();
        return view;
    }

    internal ModelsView Models => ModelPicker.Child as ModelsView ?? CreateModels();

    private ModelsView CreateModels()
    {
        var view = new ModelsView();
        view.InitializeComponent();
        ModelPicker.Child = view;
        view.ModelSpeech.Click += SettingsTabClick;
        view.ModelText.Click += SettingsTabClick;
        view.ChooseDoubao.Click += SettingsTabClick;
        view.OpenConsoleSpeechButton.Click += OpenConsole;
        view.OpenConsoleArkButton.Click += OpenConsole;
        view.SeedSave.Click += ConnectSeed;
        view.ForgetProvider.Click += ForgetSeed;
        view.ChooseSpeech.Click += SettingsTabClick;
        view.Help.Click += HelpClick;
        view.UseQwen.Click += ProviderClick;
        view.QwenEditToggle.Click += ToggleQwenEditClick;
        view.SpeechKey.PasswordChanged += SpeechKeyChanged;
        view.Workspace.TextChanged += WorkspaceChanged;
        view.Submit.Click += SubmitClick;
        view.DisconnectBtn.Click += AskDisconnectClick;
        view.ConfirmDisconnectButton.Click += ConfirmDisconnectClick;
        view.CancelDisconnectButton.Click += CancelDisconnectClick;
        view.ChooseOffline.Click += SettingsTabClick;
        view.OfflineGet.Click += DownloadOffline;
        view.OfflineUse.Click += ProviderClick;
        view.ChooseArk.Click += SettingsTabClick;
        view.ChoosePlan.Click += SettingsTabClick;
        view.UsageButton.Click += UsageClick;
        view.PlanAccountBtn.Click += OpenAccountPageClick;
        view.PlanLogoutBtn.Click += SignOutPlanClick;
        view.ModelDropdownToggle.PreviewMouseLeftButtonDown += ModelDropdownPreviewDown;
        view.ModelDropdownToggle.Checked += ModelDropdownOpened;
        view.ModelDropdownToggle.Unchecked += ModelDropdownClosed;
        view.ModelDropdownPopup.Opened += AnimatePopup;
        view.ModelDropdownPopup.Closed += ModelPopupClosed;
        view.PlanRefreshBtn.Click += ReloadPlanClick;
        view.UseGpt.Click += ProviderClick;
        view.PlanConnectBtn.Click += ConnectPlanClick;
        view.GptEffortLow.Click += GptEffortClick;
        view.GptEffortMedium.Click += GptEffortClick;
        view.GptEffortHigh.Click += GptEffortClick;
        view.ChooseDeep.Click += SettingsTabClick;
        view.OpenConsoleDeepButton.Click += OpenConsole;
        view.DeepSave.Click += ConnectDeep;
        view.DeepForget.Click += ForgetDeep;
        view.QwenEditorPanel.Visibility = _connection == null ? Visibility.Visible : Visibility.Collapsed;
        if (_modelWarning != null) Warn(_modelWarning);
        SyncGptEffortButtons();
        return view;
    }

    internal PreferencesView Options => OptionsHost.Child as PreferencesView ?? CreateOptions();

    private PreferencesView CreateOptions()
    {
        var view = new PreferencesView();
        view.InitializeComponent();
        OptionsHost.Child = view;
        view.DirectMode.Click += SwitchDelivery;
        view.PasteMode.Click += SwitchPaste;
        view.CommandMode.Click += ToggleCommand;
        view.CapsuleCaptionOption.Click += ToggleCapsuleCaptionClick;
        view.AutoStyleOption.Click += ToggleAutoStyleClick;
        view.LocalVadOption.Click += ToggleLocalVadClick;
        view.StartWithNote.Click += RuleClick;
        view.CompactPreview.Click += TogglePreview;
        view.CleanOption.Click += RuleClick;
        view.GroupOption.Click += RuleClick;
        view.SplitOption.Click += RuleClick;
        view.PreviewTopic.Click += PreviewSample;
        view.PreviewList.Click += PreviewSample;
        view.StatsOption.Click += ToggleStats;
        view.V2RefreshBtn.Click += V2RefreshUiClick;
        view.V2CtxSmart.Click += V2ContextModeClick;
        view.V2CtxTerms.Click += V2ContextModeClick;
        view.V2CtxOff.Click += V2ContextModeClick;
        view.V2Ret30.Click += V2RetentionClick;
        view.V2RetForever.Click += V2RetentionClick;
        view.V2RetOff.Click += V2RetentionClick;
        view.V2HistorySearch.TextChanged += V2HistorySearchChanged;
        view.V2CopyHistoryBtn.Click += V2CopySelectedHistoryClick;
        view.V2DeleteHistoryBtn.Click += V2DeleteSelectedHistoryClick;
        view.V2ClearHistoryBtn.Click += V2ClearHistoryClick;
        view.V2AddTermBtn.Click += V2AddTermClick;
        view.V2RememberBtn.Click += V2RememberClick;
        view.V2UndoRememberBtn.Click += V2UndoRememberClick;
        view.V2PinTermBtn.Click += V2PinTermClick;
        view.V2ToggleTermBtn.Click += V2ToggleTermClick;
        view.V2DeleteTermBtn.Click += V2DeleteTermClick;
        view.V2MineHabitsBtn.Click += V2MineHabitsClick;
        view.V2LockHabitBtn.Click += V2LockHabitClick;
        view.V2ForgetHabitBtn.Click += V2ForgetHabitClick;
        view.V2ResetHabitsBtn.Click += V2ResetHabitsClick;
        view.V2CopyInboxBtn.Click += V2CopyInboxClick;
        view.ThemeButton.Click += ToggleThemeClick;
        view.Day.Click += ChooseTheme;
        view.Warm.Click += ChooseTheme;
        view.Night.Click += ChooseTheme;
        view.CompactMotion.Click += RuleClick;
        view.DataContext = FriendArt;
        FitExample(ActualHeight);
        SyncThemeIcon(_prefs.Theme == Keyless.Core.AppTheme.Dark);
        SyncV2ReferenceControls();
        return view;
    }

    internal ProfileView ProfileEditor => ProfileSection.Child as ProfileView ?? CreateProfileEditor();

    private ProfileView CreateProfileEditor()
    {
        var view = new ProfileView();
        view.InitializeComponent();
        ProfileSection.Child = view;
        view.ProfileName.TextChanged += NameChanged;
        view.SaveProfile.Click += SaveProfileClick;
        view.StickerGalleryToggle.Click += ToggleStickerGallery;
        view.RemoveSticker.Click += RemoveStickerClick;
        view.StickerTray.PreviewKeyDown += StickerKey;
        view.StickerTray.PreviewMouseWheel += RollStickers;
        view.PreviousSticker.Click += StepSticker;
        view.NextSticker.Click += StepSticker;
        return view;
    }

    internal DeviceView AudioOptions => DeviceSection.Child as DeviceView ?? CreateAudioOptions();

    private DeviceView CreateAudioOptions()
    {
        var view = new DeviceView();
        view.InitializeComponent();
        DeviceSection.Child = view;
        view.TestMic.Click += TestMicClick;
        view.Devices.SelectionChanged += DeviceChanged;
        view.Devices.DropDownOpened += RefreshDevices;
        view.PrepareOption.Click += PrepareClick;
        view.Bind0.Click += SelectTrigger;
        view.Bind1.Click += SelectTrigger;
        view.Bind2.Click += SelectTrigger;
        view.Bind3.Click += SelectTrigger;
        return view;
    }

    internal UsageView Costs => UsageSection.Child as UsageView ?? CreateCosts();

    private UsageView CreateCosts()
    {
        var view = new UsageView();
        view.InitializeComponent();
        UsageSection.Child = view;
        view.DisconnectBilling.Click += ForgetBilling;
        view.BillingToggle.Click += OpenBilling;
        view.BillingSave.Click += AuthorizeBilling;
        view.OpenAccountPageButton.Click += OpenAccountPageClick;
        view.UsageButton.Click += UsageClick;
        view.OpenConsoleBillButton.Click += OpenConsole;
        view.BillingSave.IsEnabled = view.DisconnectBilling.IsEnabled = !_syncing;
        return view;
    }
}
