using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using Path = System.IO.Path;

namespace Keyless.App;

public partial class CloudWindow
{
    private sealed record LocalProfile(string Name, int Friend = 1, int Wear = 0);
    private int _friend, _wear;
    private LocalProfile _profile = new("");
    private string _profilePath = "";

    private void LoadProfile(string root)
    {
        _profilePath = Path.Combine(root, "profile.json");
        try
        {
            if (File.Exists(_profilePath) && new FileInfo(_profilePath).Length <= 128 * 1024)
            {
                var saved = JsonSerializer.Deserialize<LocalProfile>(File.ReadAllBytes(_profilePath));
                if (saved?.Name is { Length: <= 32 })
                {
                    _profile = saved with { Friend = Math.Clamp(saved.Friend, 1, 8), Wear = Math.Clamp(saved.Wear, 0, Companions.Accessories.Length - 1) };
                }
            }
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException
            or NotSupportedException or FormatException or ArgumentException)
        {
            Notify("无法读取个人资料，已使用默认头像");
        }
        RenderProfile();
    }

    private void EnsureProfileEditor()
    {
        if (ProfileEditor.FriendChoices.Children.Count != 0) return;
        BuildStickerTray();
        var names = Companions.Names;
        for (int i = 0; i < names.Length; i++)
        {
            int id = i;
            var preview = new Rectangle { Width = 46, Height = 46, HorizontalAlignment = HorizontalAlignment.Center };
            var scale = new ScaleTransform();
            preview.RenderTransformOrigin = new Point(.5, .55);
            preview.RenderTransform = scale;
            RenderOptions.SetBitmapScalingMode(preview, BitmapScalingMode.HighQuality);
            preview.Fill = Companions.Art(i + 1, 0);

            var button = new Button { Style = (Style)FindResource("Plain"), ToolTip = names[i],
                Height = 52, Padding = new Thickness(0), Content = preview };
            System.Windows.Automation.AutomationProperties.SetName(button, names[i]);
            void Hover(bool over)
            {
                if (AnimateSpace)
                {
                    var motion = new DoubleAnimation(over ? 1.16 : 1, TimeSpan.FromMilliseconds(160))
                    {
                        EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
                    };
                    scale.BeginAnimation(ScaleTransform.ScaleXProperty, motion);
                    scale.BeginAnimation(ScaleTransform.ScaleYProperty, motion);
                }
                else
                {
                    scale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
                    scale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
                }
            }
            button.MouseEnter += (_, _) => Hover(true);
            button.MouseLeave += (_, _) => Hover(false);
            button.Click += (_, _) =>
            {
                _friend = id + 1;
                UpdateProfileEditor();
                PopAvatar();
            };
            ProfileEditor.FriendChoices.Children.Add(new Border { Child = button, CornerRadius = new CornerRadius(11),
                Margin = new Thickness(2), BorderThickness = new Thickness(1.5) });
        }
        ResetProfileEditor();
    }

    private ImageBrush FriendArt => Companions.Art(_profile.Friend, _profile.Wear);

    private void PopAvatar()
    {
        if (!AnimateSpace) return;
        var pop = new DoubleAnimation(.9, 1, TimeSpan.FromMilliseconds(260))
        {
            EasingFunction = new BackEase { Amplitude = 1.5, EasingMode = EasingMode.EaseOut },
            FillBehavior = FillBehavior.Stop
        };
        ProfileEditor.AvatarScale.BeginAnimation(ScaleTransform.ScaleXProperty, pop);
        ProfileEditor.AvatarScale.BeginAnimation(ScaleTransform.ScaleYProperty, pop);
    }

    private string ProfileHeading => _profile.Name.Length == 0 ? "我的主页" : _profile.Name;

    private void RenderProfile()
    {
        if (PersonalPane.Child != null)
        {
            Overview.MainName.Text = ProfileHeading;
            Overview.DataContext = FriendArt;
        }
        if (LexiconPane.Child != null) Library.DataContext = FriendArt;
        if (OptionsHost.Child != null) Options.DataContext = FriendArt;
        if (CapsulePane.Child != null) Capsules.DataContext = Capsules.PreviewFriend.Fill = FriendArt;
        SettingsName.Text = _profile.Name.Length == 0 ? "个人资料" : _profile.Name;
        MainAvatar.Fill = SettingsAvatar.Fill = HomeFriend.Fill = FriendArt;
        if (_overlay != null) _overlay.Friend.Fill = FriendArt;
        ResetProfileEditor();
    }

    private void ResetProfileEditor()
    {
        if (ProfileSection.Child == null || ProfileEditor.FriendChoices.Children.Count == 0) return;
        ShowStickerGallery(false);
        _friend = _profile.Friend;
        _wear = _profile.Wear;
        ProfileEditor.ProfileName.Text = _profile.Name;
        UpdateProfileEditor();
    }

    private void NameChanged(object sender, TextChangedEventArgs e)
    {
        if (ProfileEditor.SaveProfile != null) UpdateProfileEditor();
    }

    private void PreviewOutfit(int wear)
    {
        ProfileEditor.EditAvatar.Fill = Companions.Art(_friend, wear);
        ProfileEditor.WearName.Text = Companions.Accessories[wear];
    }

    private void UpdateProfileEditor()
    {
        string name = ProfileEditor.ProfileName.Text.Trim();
        PreviewOutfit(_wear);
        for (int i = 0; i < ProfileEditor.FriendChoices.Children.Count; i++)
            MarkChoice((Border)ProfileEditor.FriendChoices.Children[i], i + 1 == _friend);
        RefreshStickerTray();
        ProfileEditor.SaveProfile.IsEnabled = name != _profile.Name || _friend != _profile.Friend || _wear != _profile.Wear;

        void MarkChoice(Border ring, bool selected)
        {
            if (selected) ring.SetResourceReference(Border.BorderBrushProperty, "MeterBrush");
            else ring.BorderBrush = Brushes.Transparent;
        }
    }

    private void SaveProfileClick(object sender, RoutedEventArgs e)
    {
        var next = new LocalProfile(ProfileEditor.ProfileName.Text.Trim(), _friend, _wear);
        string temp = _profilePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_profilePath)!);
            try
            {
                File.WriteAllBytes(temp, JsonSerializer.SerializeToUtf8Bytes(next));
                File.Move(temp, _profilePath, true);
            }
            finally { if (File.Exists(temp)) File.Delete(temp); }
            _profile = next;
            RenderProfile();
            Notify("个人资料已保存");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Notify("保存失败，请检查本机文件权限");
        }
    }
}
