using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Keyless.Core;

namespace Keyless.App;

public partial class CloudWindow
{
    private bool _expanded;
    private bool _updatingDraft;
    private bool _editorReady;

    private void ExpandDraft(object sender, RoutedEventArgs e) => SetExpanded(!_expanded);

    private void SetExpanded(bool expand, bool animate = true)
    {
        _expanded = expand;
        Home.Visibility = expand ? Visibility.Collapsed : Visibility.Visible;
        ExpandIcon.Data = Geometry.Parse(expand
            ? "M9,3 V9 H3 M15,21 V15 H21 M3,3 L9,9 M15,15 L21,21"
            : "M3,9 V3 H9 M15,21 H21 V15 M3,3 L10,10 M21,21 L14,14");
        string title = expand ? "收起文稿" : "展开文稿";
        AutomationProperties.SetName(ExpandBtn, title);
        ExpandBtn.ToolTip = title;
        double from = Composer.ActualHeight;
        double to = DraftHeight(expand);
        FitActivity();
        Composer.BeginAnimation(HeightProperty, null);
        Composer.Height = to;
        if (animate && !_prefs.ReduceMotion && _shell && IsVisible && from > 0 && SystemParameters.ClientAreaAnimation)
            Composer.BeginAnimation(HeightProperty, new DoubleAnimation(from, to, TimeSpan.FromMilliseconds(245))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
                FillBehavior = FillBehavior.Stop
            });
        if (!expand) ArrangeStrip.Visibility = Visibility.Collapsed;
    }

    private void ToggleArrange(object sender, RoutedEventArgs e)
    {
        if (Busy) return;
        if (!_expanded) SetExpanded(true);
        ArrangeStrip.Visibility = ArrangeStrip.Visibility == Visibility.Visible
            ? Visibility.Collapsed : Visibility.Visible;
    }

    private void OpenModes(object sender, RoutedEventArgs e)
    {
        if (Busy) return;
        ModeList.IsOpen = true;
        (RawMode.IsChecked == true ? RawMode : FormatMode.IsChecked == true ? FormatMode : SmartMode).Focus();
    }

    private void MaximizeApp(object sender, RoutedEventArgs e)
    {
        if (WindowState == WindowState.Maximized) SystemCommands.RestoreWindow(this);
        else SystemCommands.MaximizeWindow(this);
    }

    private void ChooseTheme(object sender, RoutedEventArgs e)
    {
        SetTheme(sender == Night ? AppTheme.Dark : sender == Warm ? AppTheme.Warm : AppTheme.Light);
    }

    private void RuleClick(object sender, RoutedEventArgs e) =>
        Notify(SavePreferences(_prefs with
        {
            ReduceMotion = CompactMotion.IsChecked == true,
            StartExpanded = StartWithNote.IsChecked == true,
            SimplifySpeech = CleanOption.IsChecked == true,
            GroupLists = GroupOption.IsChecked == true,
            SplitParagraphs = SplitOption.IsChecked == true
        }) ?? "");

    private void ToggleSidebar(object sender, RoutedEventArgs e)
    {
        if (Busy) return;
        bool expand = Sidebar.Width == 56;
        int width = _prefs.SidebarWidth;
        if (expand && width is > 0 and <= 172) width = 0;
        Notify(SavePreferences(_prefs with { CompactSidebar = !expand, SidebarWidth = width }) ?? "");
    }

    private void ToggleStats(object sender, RoutedEventArgs e) =>
        Notify(SavePreferences(_prefs with { CollectStats = StatsOption.IsChecked == true }) ?? "");

    private void ShowStatistics() =>
        StatsPane.Refresh(_statistics.Load(DateOnly.FromDateTime(DateTime.Now)), _prefs.CollectStats);

    private void TogglePreview(object sender, RoutedEventArgs e)
    {
        bool show = WritingPreview.Visibility != Visibility.Visible;
        WritingPreview.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        CompactPreview.Content = show ? "收起示例" : "看示例";
        if (show) WritingPreview.BringIntoView();
    }

    private void PreviewSample(object sender, RoutedEventArgs e) => UpdateWritingPreview();

    private void UpdateWritingPreview()
    {
        if (InputSection.Visibility != Visibility.Visible) return;
        string sample = PreviewList.IsChecked == true
            ? "今天有两件事，第一，确认时间。第二，整理会议记录。"
            : "嗯，先把听写界面的字号调大一点，并且。保留底部的切换。还有一个问题是麦克风的设置，明天再确认。";
        SpokenExample.Text = sample;
        WrittenExample.Text = AutomaticWriting.Apply(sample, _prefs);
    }

    private void SyncDeskOptions()
    {
        PrepareOption.IsChecked = _prefs.PrepareInput;
        StatsOption.IsChecked = _prefs.CollectStats;
        SizeSidebar();
        CompactMotion.IsChecked = _prefs.ReduceMotion;
        StartWithNote.IsChecked = _prefs.StartExpanded;
        SyncAmbientTimer();
        SyncTrigger();
        Day.IsChecked = _prefs.Theme == AppTheme.Light;
        Warm.IsChecked = _prefs.Theme == AppTheme.Warm;
        Night.IsChecked = _prefs.Theme == AppTheme.Dark;
        ModeLabel.Text = _prefs.Mode switch
        {
            DictationMode.Original => "原文",
            DictationMode.Structured => "长文排版",
            _ => "智能整理"
        };
        CleanOption.IsChecked = _prefs.SimplifySpeech;
        GroupOption.IsChecked = _prefs.GroupLists;
        SplitOption.IsChecked = _prefs.SplitParagraphs;
        UpdateWritingPreview();
    }
}
