using System.Windows;

namespace Keyless.App;

public partial class CloudWindow
{
    private string _settingsPage = "";
    private bool InSettings => SettingsContent.Visibility == Visibility.Visible;

    private void ProfileClick(object sender, RoutedEventArgs e)
    {
        if (Busy) return;
        SettingsSearch.Clear();
        OpenSettings("Profile");
    }

    private void PresentSettings(string page, string section)
    {
        if (!InSettings)
        {
            Notify("");
            ResetProfileEditor();
            CancelPending();
            SetSettingsSpace(true);
        }
        _settingsPage = page;
        StopTest();
        CloseModelDropdown();
        StopCapsulePreview();
        SettingsPane.Visibility = page == "Settings" ? Visibility.Visible : Visibility.Collapsed;
        CapsulePane.Visibility = page == "Capsule" ? Visibility.Visible : Visibility.Collapsed;
        PlanAccountPane.Visibility = page == "PlanAccount" ? Visibility.Visible : Visibility.Collapsed;
        if (page == "Settings") DisplaySection(section);
        else SelectCurrentTab();
        if (page == "Capsule") StartCapsulePreview();
        SyncQwenSettingsPanel();
        SyncPlanUI();
        SyncOptions();

    }

    internal void HideSettings()
    {
        if (!InSettings) return;
        _checking?.Cancel();
        _planBusy?.Cancel();
        StopTest();
        StopCapsulePreview();
        CloseModelDropdown();
        SettingsSearch.Clear();
        ClearCredentials();
        ResetProfileEditor();
        _settingsPage = "";
        if (!_openingPage) VisitPage(_activePage, "Input");
        SetSettingsSpace(false);

        if (Personal) RefreshPersonalSummary();
    }

    private void ClearCredentials()
    {
        if (ModelPicker.Child != null)
        {
            Models.SpeechKey.Clear();
            Models.SeedKey.Clear();
            Models.ArkKey.Clear();
            Models.DeepKey.Clear();
        }
        CloseBillingForm();
    }

    private void SetSettingsSpace(bool active)
    {
        MainNav.Visibility = MainContent.Visibility = active ? Visibility.Collapsed : Visibility.Visible;
        SettingsNav.Visibility = SettingsContent.Visibility = active ? Visibility.Visible : Visibility.Collapsed;
        SyncSpaceSelection();
        SizeSpacePills(AnimateSpace);
        if (active && AnimateSpace) FadeIn(SettingsBody);
    }
}
