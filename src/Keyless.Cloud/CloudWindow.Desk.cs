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

    private void MaximizeApp(object sender, RoutedEventArgs e) =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    private void CapsuleClick(object sender, RoutedEventArgs e)
    {
        if (!Busy) SelectPage("Capsule");
    }

    private void ReturnSettings(object sender, RoutedEventArgs e) => SelectPage("Settings");

    private void SectionExpanded(object sender, RoutedEventArgs e)
    {
        if (sender is not Expander chosen || e.OriginalSource != chosen) return;
        foreach (var section in new[] { SpeechSection, PlanSection, InputSection, PrivacySection, DeviceSection })
            if (section != chosen) section.IsExpanded = false;
        if (chosen == DeviceSection) RefreshDevices(null, EventArgs.Empty);
        chosen.BringIntoView();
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

    private void SyncDeskOptions()
    {
        CompactMotion.IsChecked = _prefs.ReduceMotion;
        StartWithNote.IsChecked = _prefs.StartExpanded;
        SyncAmbientTimer();
        SyncTrigger();
        Day.IsChecked = _prefs.Theme == AppTheme.Light;
        Night.IsChecked = !Day.IsChecked;
        InputSummary.Text = _prefs.InsertAtCursor ? "直接输入" : "仅预览";
        CapsuleSummary.Text = _prefs.Capsule switch
        {
            CapsuleStyle.Ribbon02 => "丝带",
            CapsuleStyle.Frosted06 => "磨砂",
            CapsuleStyle.Slim08 => "超薄",
            _ => "声纹"
        };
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
