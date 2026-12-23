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
        double to = expand ? Math.Max(180, DictatePane.ActualHeight - 48) : 96;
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
        if ((sender == Night) != (_prefs.Theme == AppTheme.Dark)) ToggleThemeClick(sender, e);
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
        if (!Busy) Notify(SavePreferences(_prefs with { CompactSidebar = !_prefs.CompactSidebar }) ?? "");
    }

    private void ToggleStats(object sender, RoutedEventArgs e) =>
        Notify(SavePreferences(_prefs with { CollectStats = StatsOption.IsChecked == true }) ?? "");

    private void ShowStatistics() =>
        StatsPane.Refresh(_statistics.Load(DateOnly.FromDateTime(DateTime.Now)), _prefs.CollectStats);

    private void SyncDeskOptions()
    {
        StatsOption.IsChecked = _prefs.CollectStats;
        bool compact = _prefs.CompactSidebar;
        SizeSidebar();
        SidebarGlyph.Data = Geometry.Parse("M3,1 H14 Q16,1 16,3 V12 Q16,14 14,14 H3 Q1,14 1,12 V3 Q1,1 3,1 Z M6,1 V14 " +
            (compact ? "M9.5,5 L12,7.5 L9.5,10" : "M12,5 L9.5,7.5 L12,10"));
        SidebarTitle.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
        SidebarButton.HorizontalAlignment = compact ? HorizontalAlignment.Center : HorizontalAlignment.Right;
        string action = compact ? "展开侧栏" : "收起侧栏";
        SidebarButton.ToolTip = action + "  Ctrl+B";
        AutomationProperties.SetName(SidebarButton, action);
        CompactMotion.IsChecked = _prefs.ReduceMotion;
        StartWithNote.IsChecked = _prefs.StartExpanded;
        SyncAmbientTimer();
        SyncTrigger();
        Day.IsChecked = _prefs.Theme == AppTheme.Light;
        Night.IsChecked = !Day.IsChecked;
        ModeLabel.Text = _prefs.Mode switch
        {
            DictationMode.Original => "原文",
            DictationMode.Structured => "长文排版",
            _ => "智能整理"
        };
        CleanOption.IsChecked = _prefs.SimplifySpeech;
        GroupOption.IsChecked = _prefs.GroupLists;
        SplitOption.IsChecked = _prefs.SplitParagraphs;
    }
}
