using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Keyless.Core.V2;

namespace Keyless.App;

public enum QuickRememberChoice
{
    RememberGlobal,
    RememberAppOnly,
    AlwaysReplace,
    IgnoreWord,
    UndoLast
}

/// <summary>
/// Lightweight floating quick-remember action menu shown near the user's selected word
/// (triggered via Ctrl+Alt+Shift+R or frontend action).
/// </summary>
internal sealed class QuickRememberMenu : Window
{
    [StructLayout(LayoutKind.Sequential)]
    private struct Point32 { public int X, Y; }

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out Point32 pt);

    private readonly Action<QuickRememberChoice> _onPick;
    private bool _picked;

    internal QuickRememberMenu(
        string selectedWord,
        string? alignedOldWord,
        string appName,
        bool canUndo,
        Rect? screenBounds,
        Action<QuickRememberChoice> onPick)
    {
        _onPick = onPick;
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        Topmost = true;
        ShowInTaskbar = false;
        ResizeMode = ResizeMode.NoResize;
        SizeToContent = SizeToContent.WidthAndHeight;
        WindowStartupLocation = WindowStartupLocation.Manual;

        var panel = new StackPanel { Margin = new Thickness(6) };

        string headerText = !string.IsNullOrEmpty(alignedOldWord)
            ? $"{alignedOldWord} → {selectedWord}"
            : selectedWord;
        panel.Children.Add(new TextBlock
        {
            Text = $"词典快捷操作 · {headerText}",
            FontSize = 11.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = new SolidColorBrush(Color.FromRgb(95, 102, 114)),
            Margin = new Thickness(10, 6, 10, 6),
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxWidth = 230
        });

        panel.Children.Add(new Separator { Margin = new Thickness(6, 0, 6, 4), Background = new SolidColorBrush(Color.FromRgb(234, 236, 240)) });

        panel.Children.Add(MakeButton("添加到个人词典（记住正确写法）", QuickRememberChoice.RememberGlobal, bold: true));
        if (!string.IsNullOrWhiteSpace(appName))
            panel.Children.Add(MakeButton($"仅在当前应用生效（{appName}）", QuickRememberChoice.RememberAppOnly));
        if (!string.IsNullOrEmpty(alignedOldWord))
            panel.Children.Add(MakeButton($"以后自动纠正（{alignedOldWord} → {selectedWord}）", QuickRememberChoice.AlwaysReplace));
        panel.Children.Add(MakeButton("忽略此词（不再自动纠错）", QuickRememberChoice.IgnoreWord));
        if (canUndo)
        {
            panel.Children.Add(new Separator { Margin = new Thickness(6, 4, 6, 4), Background = new SolidColorBrush(Color.FromRgb(234, 236, 240)) });
            panel.Children.Add(MakeButton("撤回上次记住", QuickRememberChoice.UndoLast));
        }

        Content = new Border
        {
            Background = new SolidColorBrush(Color.FromRgb(255, 255, 255)),
            BorderBrush = new SolidColorBrush(Color.FromRgb(218, 222, 228)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            MinWidth = 228,
            Effect = new System.Windows.Media.Effects.DropShadowEffect
            {
                BlurRadius = 16,
                ShadowDepth = 4,
                Opacity = 0.16,
                Color = Colors.Black
            },
            Child = panel
        };

        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) Close();
            else if (e.Key == Key.Enter) Choose(QuickRememberChoice.RememberGlobal);
        };
        Deactivated += (_, _) => { if (!_picked) Close(); };
        Loaded += (_, _) => PositionNear(screenBounds);
    }

    private Button MakeButton(string label, QuickRememberChoice choice, bool bold = false)
    {
        var btn = new Button
        {
            Content = label,
            HorizontalContentAlignment = HorizontalAlignment.Left,
            Padding = new Thickness(10, 7, 10, 7),
            Margin = new Thickness(2, 1, 2, 1),
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Foreground = new SolidColorBrush(Color.FromRgb(24, 26, 31)),
            FontSize = 12.5,
            FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal,
            Cursor = Cursors.Hand
        };
        btn.MouseEnter += (_, _) => btn.Background = new SolidColorBrush(Color.FromRgb(243, 245, 248));
        btn.MouseLeave += (_, _) => btn.Background = Brushes.Transparent;
        btn.Click += (_, _) => Choose(choice);
        return btn;
    }

    private void Choose(QuickRememberChoice choice)
    {
        if (_picked) return;
        _picked = true;
        Close();
        _onPick(choice);
    }

    private void PositionNear(Rect? screenBounds)
    {
        var dpi = VisualTreeHelper.GetDpi(this);
        double sx = dpi.DpiScaleX > 0 ? dpi.DpiScaleX : 1;
        double sy = dpi.DpiScaleY > 0 ? dpi.DpiScaleY : 1;

        double targetX, targetY;
        if (screenBounds is { } r && !r.IsEmpty)
        {
            targetX = r.Left / sx;
            targetY = r.Bottom / sy + 8;
        }
        else if (GetCursorPos(out var pt))
        {
            targetX = pt.X / sx + 8;
            targetY = pt.Y / sy + 12;
        }
        else
        {
            targetX = (SystemParameters.WorkArea.Width - ActualWidth) / 2;
            targetY = (SystemParameters.WorkArea.Height - ActualHeight) / 2;
        }

        var work = SystemParameters.WorkArea;
        Left = Math.Clamp(targetX, work.Left + 8, Math.Max(work.Left + 8, work.Right - ActualWidth - 8));
        Top = Math.Clamp(targetY, work.Top + 8, Math.Max(work.Top + 8, work.Bottom - ActualHeight - 8));
    }
}
