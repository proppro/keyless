using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Animation;
using System.Runtime.InteropServices;

namespace Keyless.App;

public partial class CloudWindow
{
    internal Window? SettingsHost { get; private set; }
    private string _settingsPage = "";
    private bool InSettings => SettingsHost?.IsVisible == true;

    private void SettingsClick(object sender, RoutedEventArgs e)
    {
        if (InSettings) SettingsHost!.Activate();
        else if (!Busy) OpenSettings("Input");
    }

    private void ProfileClick(object sender, RoutedEventArgs e)
    {
        if (Busy) return;
        SettingsSearch.Clear();
        OpenSettings("Profile");
    }

    private IInputElement? _beforeSettings;
    private const double ShadowInset = 18;

    private Window CreateSettingsHost()
    {
        var host = new Window
        {
            Owner = this, Content = DialogSurface, Title = "Keyless · 设置",
            ShowInTaskbar = false, ResizeMode = ResizeMode.NoResize,
            WindowStyle = WindowStyle.None, AllowsTransparency = true,
            Background = Brushes.Transparent,
            FontFamily = FontFamily, FontSize = FontSize, UseLayoutRounding = true,
            WindowStartupLocation = WindowStartupLocation.Manual,
            SnapsToDevicePixels = true
        };
        host.SetResourceReference(ForegroundProperty, "InkBrush");
        TextOptions.SetTextFormattingMode(host, TextFormattingMode.Ideal);
        TextOptions.SetTextRenderingMode(host, TextRenderingMode.Grayscale);
        KeyboardNavigation.SetTabNavigation(DialogSurface, KeyboardNavigationMode.Cycle);
        host.DpiChanged += (_, _) => Dispatcher.InvokeAsync(() => CenterSettings());
        host.Closing += (_, e) =>
        {
            if (_exiting) return;
            e.Cancel = true;
            HideSettings();
        };
        host.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.OemComma && Keyboard.Modifiers == ModifierKeys.Control)
            {
                SettingsSearch.Focus();
                e.Handled = true;
            }
            if (e.Key != Key.Escape) return;
            e.Handled = true;
            if (Devices.IsDropDownOpen) Devices.IsDropDownOpen = false;
            else if (ModelDropdownPopup.IsOpen) CloseModelDropdown();
            else if (SettingsSearch.Text.Length > 0) SettingsSearch.Clear();
            else if (_settingsPage == "PlanAccount" && !Busy) OpenSettings("Plan");
            else HideSettings();
        };
        return host;
    }

    private void PresentSettings(string page, string section)
    {
        SettingsHost ??= CreateSettingsHost();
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
        if (!InSettings)
        {
            Notify("");
            ResetProfileEditor();
            CancelPending();
            _beforeSettings = Keyboard.FocusedElement;
            SettingsHost.ShowActivated = ShowActivated;
            CenterSettings(opening: true);
            WindowBody.Effect = new BlurEffect { Radius = 4, RenderingBias = RenderingBias.Performance };
            WindowBody.IsEnabled = false;
            ModalShade.Visibility = Visibility.Visible;
            try
            {
                SettingsHost.Show();
                CenterSettings();
                SyncAmbientTimer();
                if (ShowActivated) SettingsSearch.Focus();
                if (_shell && !_prefs.ReduceMotion && SystemParameters.ClientAreaAnimation)
                {
                    var fade = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(145)) { FillBehavior = FillBehavior.Stop };
                    ModalShade.BeginAnimation(OpacityProperty, fade);
                    DialogSurface.BeginAnimation(OpacityProperty, fade);
                    DialogOffset.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(7, 0, TimeSpan.FromMilliseconds(180))
                        { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }, FillBehavior = FillBehavior.Stop });
                }
            }
            catch { RestoreBackdrop(); throw; }
        }
        else if (ShowActivated) SettingsHost.Activate();
    }

    private void HideSettings()
    {
        if (!InSettings) return;
        _checking?.Cancel();
        _planBusy?.Cancel();
        StopTest();
        StopCapsulePreview();
        CloseModelDropdown();
        SettingsHost!.Hide();
        RestoreBackdrop();
        SettingsSearch.Clear();
        SpeechKey.Clear();
        SeedKey.Clear();
        ArkKey.Clear();
        CloseBillingForm();
        ResetProfileEditor();
        _settingsPage = "";
    }
    private void RestoreBackdrop()
    {
        WindowBody.IsEnabled = true;
        WindowBody.Effect = null;
        ModalShade.Visibility = Visibility.Collapsed;
        SyncAmbientTimer();
        if (!_exiting && IsVisible && ShowActivated && _beforeSettings is UIElement { IsVisible: true, IsEnabled: true } previous)
            Keyboard.Focus(previous);
        _beforeSettings = null;
    }

    private void ShadeClick(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        if (ModelDropdownPopup.IsOpen) CloseModelDropdown();
        else HideSettings();
    }

    private void CenterSettings(bool opening = false)
    {
        if (SettingsHost is not { } host || (!host.IsVisible && !opening) ||
            !IsVisible || WindowState == WindowState.Minimized || WindowBody.ActualWidth < 1) return;
        var width = WindowBody.ActualWidth;
        var height = WindowBody.ActualHeight;
        // Keep the same reading width and row spacing when maximizing the main window.
        host.Width = Math.Min(width, Math.Clamp(width * .75, 660, 810) + ShadowInset * 2);
        host.Height = Math.Min(height, Math.Clamp(height * .8, 452, 576) + ShadowInset * 2);
        // Keep the seven input options visible even at the minimum desktop size.
        bool compact = host.Height - 2 * ShadowInset < 540;
        SettingsBody.Margin = compact ? new Thickness(22, 22, 34, 0) : new Thickness(38, 32, 34, 0);
        SectionIntro.Margin = new Thickness(0, 0, 0, compact ? 12 : 22);
        RulesHeading.Margin = compact ? new Thickness(0, 12, 0, 6) : new Thickness(0, 22, 0, 10);
        DirectMode.Height = PasteMode.Height = CommandMode.Height = compact ? 47 : 54;
        StartWithNote.Height = CleanOption.Height = GroupOption.Height = SplitOption.Height = compact ? 38 : 45;
        var topLeft = WindowBody.PointToScreen(new Point((width - host.Width) / 2, (height - host.Height) / 2));
        var handle = new WindowInteropHelper(host).Handle;
        if (handle == 0)
        {
            var scale = VisualTreeHelper.GetDpi(this);
            host.Left = topLeft.X / scale.DpiScaleX;
            host.Top = topLeft.Y / scale.DpiScaleY;
        }
        else
        {
            // Physical screen coordinates keep the dialog centered across mixed-DPI displays.
            const uint noSizeNoZOrderNoActivate = 0x0001 | 0x0004 | 0x0010;
            SetWindowPos(handle, 0, (int)Math.Round(topLeft.X), (int)Math.Round(topLeft.Y), 0, 0, noSizeNoZOrderNoActivate);
        }
    }

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(nint hwnd, nint after, int x, int y, int width, int height, uint flags);
}
