using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Animation;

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
        if (InSettings) HideSettings();
        if (personal != Personal) SelectPage(personal ? "Personal" : _workspacePage);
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
        SelectPage("Lexicon");
        SetLexiconSub(tab);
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
        SyncAmbientTimer();
    }

    private static void FadeIn(FrameworkElement element) =>
        element.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(150))
        { FillBehavior = FillBehavior.Stop });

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

    private void RefreshPersonalSummary()
    {
        var data = _statistics.Load(DateOnly.FromDateTime(DateTime.Now));
        var total = data?.Total(30);
        PersonalWords.Text = total?.Characters.ToString("N0") ?? "—";
        PersonalSessions.Text = total?.Sessions.ToString("N0") ?? "—";
        PersonalTrend.Children.Clear();
        PersonalDays.Text = "—";
        if (data == null) return;
        var month = Enumerable.Range(0, 30).Select(i => data[data.Today.AddDays(i - 29)]).ToArray();
        PersonalDays.Text = month.Count(d => d.Sessions > 0).ToString();
        double peak = Math.Max(1, month.Max(d => d.Characters));
        foreach (var day in month)
        {
            var bar = new Border
            {
                VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(2, 0, 2, 0),
                Height = 2 + 50 * day.Characters / peak, CornerRadius = new CornerRadius(3),
                Opacity = day.Characters == 0 ? 1 : .4 + .6 * day.Characters / peak
            };
            bar.SetResourceReference(BackgroundProperty, day.Characters == 0 ? "WellBrush" : "StatsAccent");
            PersonalTrend.Children.Add(bar);
        }
    }
}
