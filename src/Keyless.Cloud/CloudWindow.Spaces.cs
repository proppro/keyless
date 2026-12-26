using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Animation;
using Keyless.Core;

namespace Keyless.App;

public partial class CloudWindow
{
    private string _workspacePage = "Dictate";
    private bool Personal => _activePage == "Personal";
    private bool AnimateSpace => IsVisible && !_prefs.ReduceMotion && SystemParameters.ClientAreaAnimation;

    private void SwitchSpace(object sender, RoutedEventArgs e)
    {
        if (Busy) { SyncSpaceSelection(); return; }
        if (sender == NavSettings)
        {
            if (!InSettings) OpenSettings("Input");
            else SyncSpaceSelection();
            return;
        }
        bool personal = sender == PersonalSwitch;
        if (personal != Personal) SelectPage(personal ? "Personal" : _workspacePage);
        else if (InSettings) HideSettings();
        else SyncSpaceSelection();
    }

    private void SyncSpaceSelection()
    {
        NavSettings.IsChecked = InSettings;
        PersonalSwitch.IsChecked = !InSettings && Personal;
        WorkspaceSwitch.IsChecked = !InSettings && !Personal;
    }

    private void PersonalSectionClick(object sender, RoutedEventArgs e)
    {
        if (!Busy && sender is Button { Tag: string tab }) OpenSettings(tab);
    }

    private void OpenCollection(object sender, RoutedEventArgs e)
    {
        if (Busy || sender is not Button { Tag: string tab }) return;
        SelectPage("Lexicon", tab);
    }

    private void ShowSpace(bool personal)
    {
        PersonalNav.Visibility = PersonalPane.Visibility = personal ? Visibility.Visible : Visibility.Collapsed;
        WorkspaceNav.Visibility = personal ? Visibility.Collapsed : Visibility.Visible;
        SyncSpaceSelection();
        if (personal) RefreshPersonalSummary();
        SizeSpacePills(AnimateSpace);
        if (AnimateSpace)
        {
            FadeIn(personal ? PersonalNav : WorkspaceNav);
            if (personal) FadeIn(PersonalPane);
        }

    }

    private static void FadeIn(FrameworkElement element) =>
        element.BeginAnimation(OpacityProperty, new DoubleAnimation(.88, 1, TimeSpan.FromMilliseconds(105))
        { EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut }, FillBehavior = FillBehavior.Stop });

    // Stack all three spaces on the 56 DIP icon rail.
    private void ArrangeSpaceDock(bool compact)
    {
        DockPanel.SetDock(NavSettings, compact ? Dock.Bottom : Dock.Right);
        DockPanel.SetDock(PersonalSwitch, compact ? Dock.Top : Dock.Left);
        SpaceDock.HorizontalAlignment = compact ? HorizontalAlignment.Center : HorizontalAlignment.Stretch;
        SpaceDock.Width = compact ? 30 : double.NaN;
        NavSettings.Margin = compact ? new Thickness(0, 5, 0, 0) : new Thickness(5, 0, 0, 0);
        PersonalSwitch.Margin = compact ? new Thickness(0, 0, 0, 5) : new Thickness(0, 0, 5, 0);
        SizeSpacePills(false);
    }

    private void SpaceDockResized(object sender, SizeChangedEventArgs e) => SizeSpacePills(false);

    private void SizeSpacePills(bool animate)
    {
        bool compact = SidebarTitle.Visibility != Visibility.Visible;
        double wide = Math.Max(30, SpaceDock.ActualWidth - 70);
        var selected = InSettings ? NavSettings : Personal ? PersonalSwitch : WorkspaceSwitch;
        PersonalLabel.Visibility = !compact && selected == PersonalSwitch ? Visibility.Visible : Visibility.Collapsed;
        SettingsLabel.Visibility = !compact && selected == NavSettings ? Visibility.Visible : Visibility.Collapsed;
        WorkspaceLabel.Visibility = !compact && selected == WorkspaceSwitch ? Visibility.Visible : Visibility.Collapsed;
        // Only the outside widths change. Workspace fills the remaining space.
        foreach (var edge in new[] { PersonalSwitch, NavSettings })
        {
            double from = edge.ActualWidth;
            double target = !compact && selected == edge ? wide : 30;
            edge.BeginAnimation(WidthProperty, null);
            edge.Width = target;
            if (animate && !compact && Math.Abs(from - target) >= 1)
                edge.BeginAnimation(WidthProperty, new DoubleAnimation(from, target, TimeSpan.FromMilliseconds(220))
                {
                    EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
                    FillBehavior = FillBehavior.Stop
                });
        }
        if (!animate || compact) return;
        var label = InSettings ? SettingsLabel : Personal ? PersonalLabel : WorkspaceLabel;
        var fade = new DoubleAnimationUsingKeyFrames { FillBehavior = FillBehavior.Stop };
        fade.KeyFrames.Add(new DiscreteDoubleKeyFrame(0, TimeSpan.Zero));
        fade.KeyFrames.Add(new DiscreteDoubleKeyFrame(0, TimeSpan.FromMilliseconds(60)));
        fade.KeyFrames.Add(new LinearDoubleKeyFrame(1, TimeSpan.FromMilliseconds(170)));
        label.BeginAnimation(OpacityProperty, fade);
    }

    private DateOnly _chosenDay;
    private DictationStats? _calendar;

    private void BrowseMonth(object sender, RoutedEventArgs e)
    {
        int shift = Convert.ToInt32(((Button)sender).Tag);
        var today = _calendar?.Today ?? DateOnly.FromDateTime(DateTime.Now);
        var day = shift == 0 ? today : _chosenDay.AddMonths(shift);
        _chosenDay = day > today ? today : day < today.AddDays(-364) ? today.AddDays(-364) : day;
        DrawMonth();
    }

    private void DrawMonth() => Overview.ShowDate(_chosenDay, _calendar);

    private void RefreshPersonalSummary()
    {
        Overview.PersonalWordCount.Text = WordCount.Text;
        Overview.PersonalMemoryCount.Text = MemoryCount.Text;
        var data = _statistics.Load(DateOnly.FromDateTime(DateTime.Now));
        if (data != null && ReferenceEquals(data, _calendar)) return;
        _calendar = data;
        var today = DateOnly.FromDateTime(DateTime.Now);
        if (_chosenDay < today.AddDays(-364) || _chosenDay > today) _chosenDay = today;
        DrawMonth();
        var total = data?.Total(30);
        Overview.PersonalWords.Text = total?.Characters.ToString("N0") ?? "—";
        Overview.PersonalSessions.Text = total?.Sessions.ToString("N0") ?? "—";
        Overview.PersonalTrend.Update(data);
        Overview.PersonalDays.Text = data == null ? "—" : Overview.PersonalTrend.ActiveDays.ToString();
    }
}
