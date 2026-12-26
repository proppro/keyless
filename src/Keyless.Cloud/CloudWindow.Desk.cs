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
        SetTheme(sender == Options.Night ? AppTheme.Dark : sender == Options.Warm ? AppTheme.Warm : AppTheme.Light);
    }

    private void RuleClick(object sender, RoutedEventArgs e) =>
        Notify(SavePreferences(_prefs with
        {
            ReduceMotion = Options.CompactMotion.IsChecked == true,
            StartExpanded = Options.StartWithNote.IsChecked == true,
            SimplifySpeech = Options.CleanOption.IsChecked == true,
            GroupLists = Options.GroupOption.IsChecked == true,
            SplitParagraphs = Options.SplitOption.IsChecked == true
        }) ?? "");

    private void ToggleSidebar(object sender, RoutedEventArgs e)
    {
        if (Busy) return;
        bool expand = Sidebar.Width == 56;
        int width = _prefs.SidebarWidth;
        if (expand && width is > 0 and <= 172) width = 0;
        Notify(SavePreferences(_prefs with { CompactSidebar = !expand, SidebarWidth = width }) ?? "");
    }

    private void ToggleStats(object sender, RoutedEventArgs e)
    {
        Notify(SavePreferences(_prefs with { CollectStats = Options.StatsOption.IsChecked == true }) ?? "");
        RefreshActivity();
        if (_activePage == "Stats") ShowStatistics();
    }

    private void ShowStatistics() =>
        StatsPane.Refresh(_statistics.Load(DateOnly.FromDateTime(DateTime.Now)), _prefs.CollectStats);

    private void TogglePreview(object sender, RoutedEventArgs e)
    {
        bool show = Options.WritingPreview.Visibility != Visibility.Visible;
        Options.WritingPreview.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        Options.CompactPreview.Content = show ? "收起示例" : "看示例";
        if (show) Options.WritingPreview.BringIntoView();
    }

    private void PreviewSample(object sender, RoutedEventArgs e) => UpdateWritingPreview();

    private void UpdateWritingPreview()
    {
        if (!Options.InputSection.IsVisible) return;
        string sample = Options.PreviewList.IsChecked == true
            ? "今天有两件事，第一，确认时间。第二，整理会议记录。"
            : "嗯，周五下午三点在会议室碰面，并且。请带上新的设计稿。还有一个问题是下周的排班，明早再确认。";
        Options.SpokenExample.Text = sample;
        Options.WrittenExample.Text = AutomaticWriting.Apply(sample, _prefs);
    }

    private void FitExample(double height)
    {
        if (OptionsHost.Child == null) return;
        bool compact = height < 680;
        if (compact == (Options.CompactPreview.Visibility == Visibility.Visible)) return;
        Options.CompactPreview.Visibility = compact ? Visibility.Visible : Visibility.Collapsed;
        Options.WritingPreview.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
        Options.CompactPreview.Content = "看示例";
    }

    private void SyncDeskOptions()
    {
        SizeSidebar();
        SyncTrigger();
        ModeLabel.Text = _prefs.Mode switch
        {
            DictationMode.Original => "原文",
            DictationMode.Structured => "长文排版",
            _ => "智能整理"
        };
        if (DeviceSection.Child != null) AudioOptions.PrepareOption.IsChecked = _prefs.PrepareInput;
        if (OptionsHost.Child == null) return;
        Options.StatsOption.IsChecked = _prefs.CollectStats;
        Options.CompactMotion.IsChecked = _prefs.ReduceMotion;
        Options.StartWithNote.IsChecked = _prefs.StartExpanded;
        Options.Day.IsChecked = _prefs.Theme == AppTheme.Light;
        Options.Warm.IsChecked = _prefs.Theme == AppTheme.Warm;
        Options.Night.IsChecked = _prefs.Theme == AppTheme.Dark;
        Options.CleanOption.IsChecked = _prefs.SimplifySpeech;
        Options.GroupOption.IsChecked = _prefs.GroupLists;
        Options.SplitOption.IsChecked = _prefs.SplitParagraphs;
        UpdateWritingPreview();
    }
}
