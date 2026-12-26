using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace Keyless.App;

public partial class CloudWindow
{
    private static readonly (string Name, string Area, string Target, string Terms)[] Pages =
    [
        ("听写手稿", "工作区", "Dictate", "笔记 输入 试说"),
        ("词典", "工作区", "Book", "常用词 热词 误听 拼写"),
        ("记忆", "工作区", "Chat", "习惯 训练 样本"),
        ("听写统计", "工作区", "Stats", "日历 字数"),
        ("个人主页", "个人", "Personal", "空间"),
        ("个人资料", "设置", "Profile", "头像 名字 贴纸"),
        ("听写与输入", "设置", "Input", "粘贴 整理 长文 分段"),
        ("麦克风与快捷键", "设置", "Device", "录音 按键 设备 试音"),
        ("录音胶囊", "设置", "Capsule", "伙伴 波形"),
        ("外观", "设置", "Appearance", "浅色 暖色 深色 主题 动效"),
        ("豆包 ASR", "语音识别", "Doubao", "seed doubao"),
        ("千问 Flash", "语音识别", "Speech", "qwen"),
        ("SenseVoice", "语音识别", "Offline", "本地 离线 下载"),
        ("豆包 Seed", "文字整理", "Ark", "ark 方舟 doubao"),
        ("ChatGPT", "文字整理", "Plan", "openai 账号 登录"),
        ("DeepSeek", "文字整理", "Deep", "深度求索"),
        ("用量与费用", "设置", "Usage", "codex 额度 消费 账单"),
        ("数据与隐私", "设置", "Privacy", "录音 数据")
    ];

    private IInputElement? _beforeSearch;

    private void OpenFinder(object sender, RoutedEventArgs e)
    {
        if (Busy) return;
        _beforeSearch = Keyboard.FocusedElement;
        SetPool(false, false);
        ModeList.IsOpen = false;
        CloseModelDropdown();
        Finder.Visibility = Visibility.Visible;
        PageQuery.Clear();
        UpdateCommands();
        Reveal(FinderPanel);
        PageQuery.Focus();
    }

    private void HideFinder()
    {
        Finder.Visibility = Visibility.Collapsed;
        if (_beforeSearch is UIElement { IsVisible: true } previous) previous.Focus();
        _beforeSearch = null;
    }

    private void CloseFinder(object sender, RoutedEventArgs e) => HideFinder();
    private void DismissFinder(object sender, MouseButtonEventArgs e)
    {
        if (ReferenceEquals(e.OriginalSource, Finder)) HideFinder();
    }

    private void FinderKey(KeyEventArgs e)
    {
        if (e.Key == Key.Escape) HideFinder();
        else if (e.Key == Key.Enter && PageQuery.IsKeyboardFocused)
        {
            if (CommandRows.Children.OfType<Button>().FirstOrDefault() is { } first) GoToCommand(first, e);
        }
        else if (e.Key is Key.Down or Key.Up)
        {
            var items = CommandRows.Children.OfType<Button>().ToList();
            if (items.Count == 0) return;
            int next = items.FindIndex(b => b.IsKeyboardFocusWithin) + (e.Key == Key.Down ? 1 : -1);
            if (next < 0 || next >= items.Count) PageQuery.Focus();
            else { items[next].Focus(); items[next].BringIntoView(); }
        }
        else return;
        e.Handled = true;
    }

    private void FilterCommands(object sender, TextChangedEventArgs e)
    {
        if (CommandRows != null) UpdateCommands();
    }

    private void UpdateCommands()
    {
        string query = PageQuery.Text.Trim();
        PageHint.Visibility = query.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        CommandRows.Children.Clear();
        CommandScroll.ScrollToTop();
        foreach (var (name, area, target, terms) in Pages)
        {
            if (!($"{name} {area} {terms} {(area is "文字整理" or "语音识别" ? "模型" : "")}").Contains(query, StringComparison.OrdinalIgnoreCase)) continue;
            var line = new DockPanel();
            var group = new TextBlock { Text = area, FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center };
            group.SetResourceReference(ForegroundProperty, "MutedBrush");
            DockPanel.SetDock(group, Dock.Right);
            line.Children.Add(group);
            line.Children.Add(new TextBlock { Text = name, VerticalAlignment = VerticalAlignment.Center });
            var item = new Button { Style = (Style)FindResource("Plain"), Tag = target, Height = 38,
                Padding = new Thickness(14,0,14,0), HorizontalContentAlignment = HorizontalAlignment.Stretch, Content = line };
            item.Click += GoToCommand;
            CommandRows.Children.Add(item);
        }
        if (CommandRows.Children.Count == 0) CommandRows.Children.Add(new TextBlock { Text = "没有匹配的页面", Margin = new Thickness(14) });
    }

    private void GoToCommand(object sender, RoutedEventArgs e)
    {
        if (Busy || sender is not Button { Tag: string page }) return;
        HideFinder();
        SettingsSearch.Clear();
        if (page is "Book" or "Chat") SelectPage("Lexicon", page);
        else if (page is "Dictate" or "Stats" or "Personal") SelectPage(page);
        else OpenSettings(page);
    }
}
