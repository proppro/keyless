using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Shapes;

namespace Keyless.App;

public partial class CloudWindow
{
    private int _shownSticker = -1;

    private void BuildStickerTray()
    {
        // Fixed hit targets keep the mouse over the same slot as the artwork slides.
        for (int slot = 0; slot < 3; slot++)
        {
            var art = new Rectangle
            {
                RenderTransformOrigin = new Point(.5, .5), IsHitTestVisible = false,
                RenderTransform = new TransformGroup { Children = { new ScaleTransform(), new TranslateTransform() } },
                Effect = new DropShadowEffect { BlurRadius = 5, ShadowDepth = 2, Direction = 270, Opacity = .20 }
            };
            var button = new Button
            {
                Content = art, Cursor = Cursors.Hand, IsTabStop = slot == 1,
                Style = (Style)FindResource("StickerButton")
            };
            button.Click += (_, _) => SelectSticker((int)button.Tag);
            button.MouseEnter += (_, _) => HoverSticker(button, true);
            button.MouseLeave += (_, _) => HoverSticker(button, false);
            ProfileEditor.WearChoices.Children.Add(button);
        }
        for (int i = 0; i < Companions.Accessories.Length; i++)
        {
            int id = i;
            int size = id == 0 ? 20 : 40;
            var item = new Button
            {
                Content = new Rectangle { Fill = Companions.Sticker(id), Width = size, Height = size },
                Style = (Style)FindResource("Plain"), Padding = new Thickness(0), Height = 48,
                ToolTip = Companions.Accessories[id]
            };
            AutomationProperties.SetName(item, Companions.Accessories[id]);
            item.MouseEnter += (_, _) => PreviewOutfit(id);
            item.MouseLeave += (_, _) => PreviewOutfit(_wear);
            item.Click += (_, _) => SelectSticker(id);
            ProfileEditor.StickerGallery.Children.Add(new Border { Child = item, Margin = new Thickness(2), CornerRadius = new CornerRadius(10) });
        }
    }

    private void ToggleStickerGallery(object sender, RoutedEventArgs e) =>
        ShowStickerGallery(ProfileEditor.StickerGallery.Visibility != Visibility.Visible);

    private void ShowStickerGallery(bool open)
    {
        ProfileEditor.StickerGallery.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        ProfileEditor.StickerWheel.Visibility = open ? Visibility.Collapsed : Visibility.Visible;
        ProfileEditor.StickerGalleryLabel.Text = open ? "收起" : "全部贴纸";
    }

    private static int WrapSticker(int id)
    {
        int count = Companions.Accessories.Length;
        return (id + count) % count;
    }

    private void SelectSticker(int id)
    {
        _wear = WrapSticker(id);
        UpdateProfileEditor();
        PopAvatar();
    }

    private void RemoveStickerClick(object sender, RoutedEventArgs e) => SelectSticker(0);
    private void StepSticker(object sender, RoutedEventArgs e) => SelectSticker(_wear + (sender == ProfileEditor.NextSticker ? 1 : -1));

    private void RollStickers(object sender, MouseWheelEventArgs e)
    {
        if (ProfileEditor.StickerGallery.IsVisible) return;
        SelectSticker(_wear - Math.Sign(e.Delta));
        e.Handled = true;
    }

    private void StickerKey(object sender, KeyEventArgs e)
    {
        if (Keyboard.Modifiers != ModifierKeys.None || ProfileEditor.StickerGallery.IsVisible) return;
        switch (e.Key)
        {
            case Key.Left: SelectSticker(_wear - 1); break;
            case Key.Right: SelectSticker(_wear + 1); break;
            case Key.Home: SelectSticker(0); break;
            case Key.End: SelectSticker(Companions.Accessories.Length - 1); break;
            default: return;
        }
        e.Handled = true;
    }

    private void HoverSticker(Button button, bool over)
    {
        if (button.Tag is not int id) return;
        PreviewOutfit(over ? id : _wear);
        var art = (Rectangle)button.Content;
        if (id == _wear) return;
        art.Opacity = over ? 1 : .58;
        var scale = (ScaleTransform)((TransformGroup)art.RenderTransform).Children[0];
        var zoom = AnimateSpace ? new DoubleAnimation(over ? 1.19 : 1, TimeSpan.FromMilliseconds(150))
            { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } } : null;
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, zoom);
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, zoom);
    }

    private void RefreshStickerTray()
    {
        if (_shownSticker == _wear || ProfileEditor.WearChoices.Children.Count == 0) return;
        bool animate = _shownSticker >= 0 && ProfileSection.IsVisible && AnimateSpace;
        int step = WrapSticker(_wear - _shownSticker) <= Companions.Accessories.Length / 2 ? 1 : -1;
        _shownSticker = _wear;
        ProfileEditor.RemoveSticker.Visibility = _wear == 0 ? Visibility.Hidden : Visibility.Visible;
        Color wash = _wear switch
        {
            1 or 3 or 8 or 10 or 12 or 13 or 18 or 19 or 26 => Color.FromArgb(32, 255, 138, 164),
            2 or 6 or 9 or 15 or 20 or 23 or 24 or 25 => Color.FromArgb(38, 255, 204, 93),
            4 or 5 or 14 or 16 or 22 => Color.FromArgb(32, 124, 172, 255),
            7 or 17 => Color.FromArgb(32, 203, 156, 110),
            11 or 21 or 27 => Color.FromArgb(38, 103, 213, 163),
            _ => Colors.Transparent
        };
        ProfileEditor.StickerTint.Background = new SolidColorBrush(wash);
        for (int i = 0; i < ProfileEditor.WearChoices.Children.Count; i++)
        {
            int id = WrapSticker(_wear + i - 1);
            var button = (Button)ProfileEditor.WearChoices.Children[i];
            button.Tag = id;
            button.ToolTip = Companions.Accessories[id];
            AutomationProperties.SetName(button, (i == 1 ? "已选择 " : "") + Companions.Accessories[id]);
            var art = (Rectangle)button.Content;
            art.Fill = Companions.Sticker(id);
            art.Width = art.Height = (i == 1 ? 69 : 42) * (id == 0 ? .54 : 1);
            art.Opacity = i == 1 ? 1 : .58;
            var transforms = ((TransformGroup)art.RenderTransform).Children;
            var scale = (ScaleTransform)transforms[0];
            var move = (TranslateTransform)transforms[1];
            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            DoubleAnimation? Motion(double from, double to) => animate
                ? new DoubleAnimation(from, to, TimeSpan.FromMilliseconds(210)) { EasingFunction = ease, FillBehavior = FillBehavior.Stop }
                : null;
            move.BeginAnimation(TranslateTransform.XProperty, Motion(step * 24, 0));
            var grow = Motion(i == 1 ? .7 : .9, 1);
            scale.BeginAnimation(ScaleTransform.ScaleXProperty, grow);
            scale.BeginAnimation(ScaleTransform.ScaleYProperty, grow);
        }
        for (int i = 0; i < ProfileEditor.StickerGallery.Children.Count; i++)
        {
            var tile = (Border)ProfileEditor.StickerGallery.Children[i];
            if (i == _wear) tile.SetResourceReference(BackgroundProperty, "SurfaceBrush");
            else tile.Background = Brushes.Transparent;
        }
    }
}
