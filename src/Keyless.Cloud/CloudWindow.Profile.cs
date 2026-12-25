using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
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
                    _profile = saved with { Friend = Math.Clamp(saved.Friend, 1, 8), Wear = Math.Clamp(saved.Wear, 0, 5) };
                }
            }
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException
            or NotSupportedException or FormatException or ArgumentException)
        {
            Notify("无法读取个人资料，已使用默认头像");
        }
        BuildFriends();
        RenderProfile();
    }

    private void BuildFriends()
    {
        AddChoices(FriendChoices, Companions.Names, false);
        AddChoices(WearChoices, Companions.Accessories, true);
    }

    private void AddChoices(Panel panel, string[] names, bool accessory)
    {
        for (int i = 0; i < names.Length; i++)
        {
            int id = i;
            var preview = new Rectangle { Width = 46, Height = 46, HorizontalAlignment = HorizontalAlignment.Center };
            var content = new StackPanel { Children = { preview } };
            if (accessory)
            {
                preview.Fill = Companions.Sticker(id);
                preview.Width = preview.Height = id is 0 or 3 ? 26 : 38;
            }
            else preview.Fill = Companions.Art(i + 1, 0);

            var button = new Button { Style = (Style)FindResource("Plain"), ToolTip = names[i],
                Height = 52, Padding = new Thickness(0), Content = content };
            System.Windows.Automation.AutomationProperties.SetName(button, names[i]);
            button.Click += (_, _) =>
            {
                if (accessory) _wear = id;
                else _friend = id + 1;
                UpdateProfileEditor();
            };
            panel.Children.Add(new Border { Child = button, CornerRadius = new CornerRadius(11),
                Margin = new Thickness(2), BorderThickness = new Thickness(1.5) });
        }
    }

    private ImageBrush FriendArt => Companions.Art(_profile.Friend, _profile.Wear);

    private void RenderProfile()
    {
        MainName.Text = SettingsName.Text = _profile.Name.Length == 0 ? "个人资料" : _profile.Name;
        MainAvatar.Fill = SettingsAvatar.Fill = HomeFriend.Fill = PreviewFriend.Fill = FriendArt;
        if (_overlay != null) _overlay.Friend.Fill = FriendArt;
        ResetProfileEditor();
    }

    private void ResetProfileEditor()
    {
        _friend = _profile.Friend;
        _wear = _profile.Wear;
        ProfileName.Text = _profile.Name;
        UpdateProfileEditor();
    }

    private void NameChanged(object sender, TextChangedEventArgs e)
    {
        if (SaveProfile != null) UpdateProfileEditor();
    }

    private void UpdateProfileEditor()
    {
        string name = ProfileName.Text.Trim();
        EditAvatar.Fill = Companions.Art(_friend, _wear);
        for (int i = 0; i < FriendChoices.Children.Count; i++)
            MarkChoice((Border)FriendChoices.Children[i], i + 1 == _friend);
        for (int i = 0; i < WearChoices.Children.Count; i++)
        {
            var ring = (Border)WearChoices.Children[i];
            MarkChoice(ring, i == _wear);
        }
        SaveProfile.IsEnabled = name != _profile.Name || _friend != _profile.Friend || _wear != _profile.Wear;

        void MarkChoice(Border ring, bool selected)
        {
            if (selected) ring.SetResourceReference(Border.BorderBrushProperty, "AccentBrush");
            else ring.BorderBrush = Brushes.Transparent;
        }
    }

    private void SaveProfileClick(object sender, RoutedEventArgs e)
    {
        var next = new LocalProfile(ProfileName.Text.Trim(), _friend, _wear);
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
