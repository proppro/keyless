using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;

namespace Keyless.App;

public partial class CloudWindow
{
    private string _returnPage = "Dictate";
    private bool InSettings => _activePage is "Settings" or "Capsule" or "PlanAccount";

    private void SettingsTabClick(object sender, RoutedEventArgs e)
    {
        if (sender is not RadioButton { Tag: string tab }) return;
        if (Busy) { SelectCurrentTab(); return; }
        OpenSettings(tab);
    }

    private void SelectCurrentTab()
    {
        var active = _activePage switch
        {
            "PlanAccount" => TabPlan,
            "Capsule" => TabCapsule,
            _ when DeviceSection.Visibility == Visibility.Visible => TabDevice,
            _ when SpeechSection.Visibility == Visibility.Visible => TabSpeech,
            _ when PlanSection.Visibility == Visibility.Visible => TabPlan,
            _ when PrivacySection.Visibility == Visibility.Visible => TabPrivacy,
            _ when AppearanceSection.Visibility == Visibility.Visible => TabAppearance,
            _ => TabInput
        };
        active.IsChecked = true;
        SettingsHeading.Text = AutomationProperties.GetName(active);
    }

    internal void OpenSettings(string tab)
    {
        if (_run != null) return;
        if (tab == "Capsule") { SelectPage("Capsule"); return; }
        if (_activePage != "Settings") { SelectPage("Settings", tab); return; }
        DisplaySection(tab);
    }

    private void DisplaySection(string tab)
    {
        StopTest();
        CloseModelDropdown();
        foreach (var panel in new[] { InputSection, DeviceSection, SpeechSection, PlanSection, PrivacySection, AppearanceSection })
            panel.Visibility = panel.Name == tab + "Section" ? Visibility.Visible : Visibility.Collapsed;
        PlanSummary.Visibility = tab == "Plan" ? Visibility.Visible : Visibility.Collapsed;
        if (tab == "Device") RefreshDevices(null, EventArgs.Empty);
        SelectCurrentTab();
        SettingsPane.ScrollToTop();
    }

    private void CloseSettings(object sender, RoutedEventArgs e)
    {
        if (!Busy) SelectPage(_returnPage);
    }

    private void FilterSettings(object sender, TextChangedEventArgs e)
    {
        if (SettingsTabs == null) return;
        string query = SettingsSearch.Text.Trim();
        SearchHint.Visibility = query.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        bool found = false;
        foreach (var item in SettingsTabs.Children.OfType<RadioButton>())
        {
            string terms = AutomationProperties.GetName(item) + " " + AutomationProperties.GetHelpText(item);
            bool match = terms.Contains(query, StringComparison.OrdinalIgnoreCase);
            item.Visibility = match ? Visibility.Visible : Visibility.Collapsed;
            found |= match;
        }
        NoSettings.Visibility = found ? Visibility.Collapsed : Visibility.Visible;
    }

    private void SearchKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || Busy) return;
        if (SettingsTabs.Children.OfType<RadioButton>().FirstOrDefault(t => t.IsVisible)?.Tag is string tab)
        {
            SettingsSearch.Clear();
            OpenSettings(tab);
            e.Handled = true;
        }
    }

    private double _dragStart;
    private double LimitSidebar(double width) =>
        Math.Clamp(width, 172, Math.Clamp(ActualWidth - 588, 172, 300));

    private void SizeSidebar()
    {
        bool compact = !InSettings && _prefs.CompactSidebar;
        double desired = _prefs.SidebarWidth > 0 ? _prefs.SidebarWidth : Math.Round(ActualWidth * 212 / 1080);
        Sidebar.Width = compact ? 56 : LimitSidebar(desired);
        SidebarGrip.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
    }

    private void SidebarDragStart(object sender, DragStartedEventArgs e) => _dragStart = Sidebar.ActualWidth;

    private void SidebarDrag(object sender, DragDeltaEventArgs e)
    {
        if (!Busy) Sidebar.Width = LimitSidebar(Sidebar.Width + e.HorizontalChange);
    }

    private void SidebarDragEnd(object sender, DragCompletedEventArgs e)
    {
        if (Busy || e.Canceled) { SizeSidebar(); return; }
        if (Math.Abs(_dragStart - Sidebar.Width) >= 1) SaveSidebarWidth(Sidebar.Width);
    }

    private void SaveSidebarWidth(double value)
    {
        if (Busy) return;
        Notify(SavePreferences(_prefs with { SidebarWidth = (int)Math.Round(value) }) ?? "");
    }

    private void AutoSidebar(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        SaveSidebarWidth(0);
    }

    private void SidebarKey(object sender, KeyEventArgs e)
    {
        if (e.Key is not (Key.Left or Key.Right or Key.Home)) return;
        SaveSidebarWidth(e.Key == Key.Home ? 0 : LimitSidebar(Sidebar.Width + (e.Key == Key.Left ? -8 : 8)));
        e.Handled = true;
    }
}
