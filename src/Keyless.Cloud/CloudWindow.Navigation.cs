using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace Keyless.App;

public partial class CloudWindow
{

    private void SettingsTabClick(object sender, RoutedEventArgs e)
    {
        if (sender is not RadioButton { Tag: string tab }) return;
        if (Busy) { SelectCurrentTab(); return; }
        if (sender is RadioButton row && ModelChoices.Children.Contains(row) && tab == _lastModel &&
            (DoubaoSection.IsVisible || SpeechSection.IsVisible || PlanSection.IsVisible || RulesPane.IsVisible))
        {
            StopTest();
            CloseModelDropdown();
            row.IsChecked = false;
            DoubaoSection.Visibility = SpeechSection.Visibility = PlanSection.Visibility =
                RulesPane.Visibility = PlanSummary.Visibility = Visibility.Collapsed;
            return;
        }
        OpenSettings(MatchModel(tab));
    }

    private string MatchModel(string tab)
    {
        if (tab != "Model") return tab;
        string query = SettingsSearch.Text.Trim();
        if (query.Length == 0) return _lastModel;
        bool Matches(string terms) => terms.Contains(query, StringComparison.OrdinalIgnoreCase);
        if (Matches("ChatGPT 账户")) return "Plan";
        if (Matches("千问 Qwen")) return "Speech";
        if (Matches("本地规则")) return "Rules";
        if (Matches("方舟 文字整理")) return "Ark";
        if (Matches("豆包 语音识别 Seed ASR")) return "Doubao";
        return _lastModel;
    }

    private void SelectCurrentTab()
    {
        var active = _settingsPage switch
        {
            "PlanAccount" => TabModel,
            "Capsule" => TabCapsule,
            _ when ModelPicker.Visibility == Visibility.Visible => TabModel,
            _ when DeviceSection.Visibility == Visibility.Visible => TabDevice,
            _ when UsageSection.Visibility == Visibility.Visible => TabUsage,
            _ when ProfileSection.Visibility == Visibility.Visible => TabProfile,
            _ when PrivacySection.Visibility == Visibility.Visible => TabPrivacy,
            _ when AppearanceSection.Visibility == Visibility.Visible => TabAppearance,
            _ => TabInput
        };
        active.IsChecked = true;
        SettingsHeading.Text = AutomationProperties.GetName(active);
        SectionIntro.Text = active.Tag switch
        {
            "Input" => "设置听写结束后的输入方式和整理规则。",
            "Profile" => "头像和名称仅在这台电脑上显示。",
            "Device" => "选择录音设备和听写快捷键。",
            "Appearance" => "调整界面主题和动画效果。",
            "Privacy" => "管理本机保存的数据。",
            _ => ""
        };
    }

    internal void OpenSettings(string tab)
    {
        if (_run != null) return;
        if (tab == "Capsule") { SelectPage("Capsule"); return; }
        SelectPage("Settings", tab);
    }

    private string _lastModel = "Doubao", _recognition = "Doubao", _editingTab = "Ark";

    private void ShowModelPicker(string tab)
    {
        bool speech = tab is "Doubao" or "Speech";
        bool edit = tab is "Ark" or "Plan" or "Rules";
        ModelPicker.Visibility = speech || edit ? Visibility.Visible : Visibility.Collapsed;
        if (!speech && !edit) return;
        _lastModel = tab;
        var head = edit ? ChooseArk : ChooseDoubao;
        if (ModelChoices.Children.IndexOf(head) + 1 != ModelChoices.Children.IndexOf(DoubaoSection))
        {
            ModelChoices.Children.Remove(DoubaoSection);
            ModelChoices.Children.Insert(ModelChoices.Children.IndexOf(head) + 1, DoubaoSection);
        }
        if (speech) _recognition = tab;
        else _editingTab = tab;
        ModelSpeech.IsChecked = speech;
        ModelText.IsChecked = edit;
        foreach (var item in ModelChoices.Children.OfType<RadioButton>())
        {
            item.Visibility = (item.Tag is "Doubao" or "Speech") == speech ? Visibility.Visible : Visibility.Collapsed;
            item.IsChecked = Equals(item.Tag, tab);
        }
        SeedFields.Visibility = speech ? Visibility.Visible : Visibility.Collapsed;
        ArkFields.Visibility = edit ? Visibility.Visible : Visibility.Collapsed;
        RulesPane.Visibility = tab == "Rules" ? Visibility.Visible : Visibility.Collapsed;
    }

    private void DisplaySection(string tab)
    {
        StopTest();
        Notify("");
        CloseModelDropdown();
        tab = tab switch { "Model" => _lastModel, "Recognition" => _recognition, "Editing" => _editingTab, _ => tab };
        ShowModelPicker(tab);
        if (tab == "Ark") tab = "Doubao";
        foreach (var panel in new[] { InputSection, DeviceSection, DoubaoSection, UsageSection, SpeechSection, PlanSection, PrivacySection, AppearanceSection, ProfileSection })
            panel.Visibility = panel.Name == tab + "Section" ? Visibility.Visible : Visibility.Collapsed;
        PlanSummary.Visibility = tab == "Plan" ? Visibility.Visible : Visibility.Collapsed;
        if (tab is "Usage" or "Doubao") FillProviderFields();
        if (tab == "Usage" && _shell && _useDevice) _ = SyncUsageAsync();
        if (tab != "Usage") CloseBillingForm();
        SectionIntro.Visibility = tab is "Doubao" or "Plan" or "Speech" or "Rules" or "Usage" ? Visibility.Collapsed : Visibility.Visible;
        if (tab == "Device") RefreshDevices(null, EventArgs.Empty);
        SelectCurrentTab();
        SettingsPane.ScrollToTop();
    }

    private void CloseSettings(object sender, RoutedEventArgs e)
    {
        HideSettings();
    }

    private void FilterSettings(object sender, TextChangedEventArgs e)
    {
        if (SettingsTabs == null) return;
        string query = SettingsSearch.Text.Trim();
        SearchHint.Visibility = query.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        bool found = false;
        foreach (var item in SettingsTabs.Children.OfType<RadioButton>().Append(TabProfile))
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
        if (SettingsTabs.Children.OfType<RadioButton>().Append(TabProfile).FirstOrDefault(t => t.IsVisible)?.Tag is string tab)
        {
            tab = MatchModel(tab);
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
        // Extra space belongs to the editor. LimitSidebar still constrains user widths on narrow windows.
        // Narrow windows can reclaim space without triggering the manual icon-only mode.
        double width = _prefs.SidebarWidth > 0 ? _prefs.SidebarWidth
            : Math.Clamp(Math.Round((ActualWidth > 0 ? ActualWidth : Width) * 212 / 1080), 180, 212);
        SetSidebarWidth(_prefs.CompactSidebar ? 56 : width);
    }

    private void SetSidebarWidth(double width)
    {
        bool compact = width <= 172;
        Sidebar.Width = compact ? 56 : LimitSidebar(width);
        if ((SidebarTitle.Visibility == Visibility.Collapsed) == compact && SidebarButton.ToolTip != null) return;
        SidebarGlyph.Data = Geometry.Parse("M3,1 H14 Q16,1 16,3 V12 Q16,14 14,14 H3 Q1,14 1,12 V3 Q1,1 3,1 Z M6,1 V14 " +
            (compact ? "M9.5,5 L12,7.5 L9.5,10" : "M12,5 L9.5,7.5 L12,10"));
        SidebarTitle.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
        SidebarButton.HorizontalAlignment = compact ? HorizontalAlignment.Center : HorizontalAlignment.Right;
        string action = compact ? "展开侧栏" : "收起侧栏";
        SidebarButton.ToolTip = action + "  Ctrl+B";
        AutomationProperties.SetName(SidebarButton, action);
    }

    private void SidebarDragStart(object sender, DragStartedEventArgs e) => _dragStart = Sidebar.ActualWidth;

    private void SidebarDrag(object sender, DragDeltaEventArgs e)
    {
        if (Busy) return;
        // Use the pointer in the parent grid so snapping the thumb cannot reverse the next delta.
        double width = SidebarGrip.IsDragging ? Mouse.GetPosition(WindowBody).X + 3 : Sidebar.Width + e.HorizontalChange;
        SetSidebarWidth(width);
    }

    private void SidebarDragEnd(object sender, DragCompletedEventArgs e)
    {
        if (Busy || e.Canceled) { SizeSidebar(); return; }
        if (Math.Abs(_dragStart - Sidebar.Width) >= 1) SaveSidebarWidth(Sidebar.Width);
    }

    private void SaveSidebarWidth(double value)
    {
        if (Busy) return;
        bool compact = value is > 0 and <= 172;
        int preferred = compact ? _prefs.SidebarWidth : (int)Math.Round(value);
        Notify(SavePreferences(_prefs with { SidebarWidth = preferred, CompactSidebar = compact }) ?? "");
    }

    private void AutoSidebar(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        SaveSidebarWidth(0);
    }

    private void SidebarKey(object sender, KeyEventArgs e)
    {
        if (e.Key is not (Key.Left or Key.Right or Key.Home)) return;
        SaveSidebarWidth(e.Key == Key.Home ? 0 : Sidebar.Width == 56 && e.Key == Key.Right ? 180 : LimitSidebar(Sidebar.Width + (e.Key == Key.Left ? -8 : 8)));
        e.Handled = true;
    }
}
