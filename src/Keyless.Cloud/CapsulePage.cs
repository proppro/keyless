using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Keyless.Core;

namespace Keyless.App;

public partial class CloudWindow
{
    private readonly DispatcherTimer _capPrevTimer = new() { Interval = TimeSpan.FromMilliseconds(38) };
    private double _capSimPhase;

    private void InitCapsulePage()
    {
        RefreshCapsuleCards();
        ApplyPreviewCapsuleAppearance();
    }

    private void StartCapsulePreview()
    {
        ApplyPreviewCapsuleAppearance();
        if (CapPrevActive.IsChecked == true) _capPrevTimer.Start();
        else { _capPrevTimer.Stop(); PreviewCapVisual.Reset(); }
    }

    private void StopCapsulePreview() => _capPrevTimer.Stop();

    private void CapPreviewTick(object? sender, EventArgs e)
    {
        if (CapPrevSilent.IsChecked == true)
        {
            PreviewCapVisual.Reset();
            return;
        }
        _capSimPhase += 0.14;
        float env = (float)(0.24 + 0.72 * Math.Abs(Math.Sin(_capSimPhase * 0.72) * Math.Cos(_capSimPhase * 0.31) + 0.28 * Math.Sin(_capSimPhase * 1.4)));
        PreviewCapVisual.Push(env);
    }

    private void CapPrevStateClick(object sender, RoutedEventArgs e)
    {
        if (CapPrevSilent.IsChecked == true)
        {
            _capPrevTimer.Stop();
            PreviewCapVisual.Reset();
        }
        else
        {
            _capPrevTimer.Start();
        }
    }

    private void SelectCapsuleColor(object sender, RoutedEventArgs e)
    {
        if (Busy || sender is not Button { Tag: string tag }) return;
        var tone = Enum.Parse<CapsuleColor>(tag);
        Notify(SavePreferences(_prefs with { CapsuleTone = tone }) ?? "");
        ApplyPreviewCapsuleAppearance();
        RefreshCapsuleCards();
        _overlay?.ApplyAppearance(_prefs.Capsule, _prefs.CapsuleTone);
    }

    private void SelectCapsuleStyle(object sender, RoutedEventArgs e)
    {
        if (Busy || sender is not RadioButton { Tag: string tag }) return;
        var style = Enum.Parse<CapsuleStyle>(tag);
        Notify(SavePreferences(_prefs with { Capsule = style }) ?? "");
        ApplyPreviewCapsuleAppearance();
        RefreshCapsuleCards();
        _overlay?.ApplyAppearance(_prefs.Capsule, _prefs.CapsuleTone);
    }

    private void PreviewDesktopClick(object sender, RoutedEventArgs e)
    {
        if (Busy) return;
        Overlay.PreviewDemo(_prefs.Capsule, _prefs.CapsuleTone);
    }

    private void ApplyPreviewCapsuleAppearance()
    {
        var style = _prefs.Capsule;
        var tone = _prefs.CapsuleTone;
        bool white = tone == CapsuleColor.White;
        bool frosted = style == CapsuleStyle.Frosted06;
        bool slim = style == CapsuleStyle.Slim08;

        bool companion = style == CapsuleStyle.Companion;
        PreviewFriend.Visibility = companion ? Visibility.Visible : Visibility.Collapsed;
        PreviewCapDot.Visibility = companion ? Visibility.Collapsed : Visibility.Visible;
        double h = companion ? 50 : slim ? 28 : 38;
        PreviewCapShell.Height = h;
        PreviewCapShell.CornerRadius = new CornerRadius(h / 2);
        PreviewCapRim.CornerRadius = new CornerRadius(Math.Max(4, h / 2 - 1));
        PreviewCapDot.Width = PreviewCapDot.Height = slim ? 6.5 : 7.5;
        PreviewCapVisual.Width = companion ? 96 : style == CapsuleStyle.Ribbon02 ? 96 : slim ? 88 : 84;
        PreviewCapVisual.Height = companion ? 28 : slim ? 14 : 18;

        Color bg = (white, frosted) switch
        {
            (true, false) => Color.FromRgb(255, 255, 255),
            (true, true) => Color.FromArgb(222, 255, 255, 255),
            (false, false) => Color.FromRgb(19, 20, 24),
            (false, true) => Color.FromArgb(208, 19, 20, 24)
        };
        Color border = (white, frosted) switch
        {
            (true, false) => Color.FromRgb(226, 232, 240),
            (true, true) => Color.FromArgb(72, 14, 17, 23),
            (false, false) => Color.FromRgb(44, 48, 60),
            (false, true) => Color.FromArgb(64, 255, 255, 255)
        };
        Color inner = white
            ? Color.FromArgb(frosted ? (byte)235 : (byte)200, 255, 255, 255)
            : Color.FromArgb(frosted ? (byte)42 : (byte)22, 255, 255, 255);

        PreviewCapShell.Background = new SolidColorBrush(bg);
        PreviewCapShell.BorderBrush = new SolidColorBrush(border);
        PreviewCapRim.BorderBrush = new SolidColorBrush(inner);
        PreviewCapDot.Fill = new SolidColorBrush(white ? Color.FromRgb(229, 69, 87) : Color.FromRgb(244, 91, 105));
        PreviewCapShadow.Color = white ? Color.FromRgb(14, 17, 23) : Colors.Black;
        PreviewCapShadow.Opacity = white ? 0.16 : 0.48;

        PreviewCapVisual.Configure(style, tone);
        if (CapPrevSilent.IsChecked == true) PreviewCapVisual.Reset();
    }

    private void RefreshCapsuleCards()
    {
        if (CapColorWhiteBtn == null) return;
        StyleSwatch(CapColorWhiteBtn, _prefs.CapsuleTone == CapsuleColor.White);
        StyleSwatch(CapColorBlackBtn, _prefs.CapsuleTone == CapsuleColor.Black);
        CapFriend.IsChecked = _prefs.Capsule == CapsuleStyle.Companion;
        CapStyle01Btn.IsChecked = _prefs.Capsule == CapsuleStyle.Porcelain01;
        CapStyle02Btn.IsChecked = _prefs.Capsule == CapsuleStyle.Ribbon02;
        CapStyle06Btn.IsChecked = _prefs.Capsule == CapsuleStyle.Frosted06;
        CapStyle08Btn.IsChecked = _prefs.Capsule == CapsuleStyle.Slim08;
    }

    private void StyleSwatch(Button btn, bool active)
    {
        btn.BorderBrush = active ? (Brush)FindResource("InkBrush") : Brushes.Transparent;
        btn.BorderThickness = new Thickness(active ? 2 : 0);
    }
}
