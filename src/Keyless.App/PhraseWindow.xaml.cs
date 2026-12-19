using System.Windows;
using Keyless.Core;

namespace Keyless.App;

public partial class PhraseWindow : Window
{
    private readonly PersonalLibrary? _library;
    private readonly Scene _scene;
    private readonly WritingStyle _style;
    internal PersonalLibrary? Updated { get; private set; }

    internal PhraseWindow(string example)
    {
        InitializeComponent();
        Heading.Text = Title = "文字试用";
        Height = 335;
        Explanation.Text = "输入一段原话，试用当前模式、词典和整句记忆。仅在本机预览，不调用在线服务，也不加入历史记录。";
        Correction.Visibility = Visibility.Collapsed;
        Original.MaxLength = 2048;
        Original.Text = example;
        Original.AcceptsReturn = true;
        SaveButton.Content = "查看结果";
        Loaded += (_, _) => { Original.Focus(); Original.SelectAll(); };
    }

    internal PhraseWindow(PersonalLibrary library, WritingStyle defaultStyle)
    {
        InitializeComponent();
        _library = library;
        Heading.Text = Title = "新增记忆";
        SaveButton.Content = "确认新增";
        Height = 514;
        Explanation.Text = "输入你常说的原话和希望使用的写法。原话、场景、模式都匹配时提示核对。仅存本机，用当前 Windows 账户加密。";
        ScopePicker.Visibility = Visibility.Visible;
        OriginalHeading.Text = "常说的原话";
        Original.MaxLength = PersonalLibrary.PhraseLength;
        StylePicker.SelectedIndex = defaultStyle == WritingStyle.Chat ? 1 : 0;
        Loaded += (_, _) => Original.Focus();
    }

    internal PhraseWindow(PersonalLibrary library, Scene scene, WritingStyle style, string raw, string preferred)
    {
        InitializeComponent();
        (_library, _scene, _style) = (library, scene, style);
        Original.Text = raw;
        Original.IsReadOnly = true;
        Preferred.Text = preferred;
        Explanation.Text = PersonalLibrary.Scope(scene, style) +
            "。仅在原话和场景、模式相同时建议此写法，不自动输入。原文与修改稿保存在本机，使用当前 Windows 账户加密。";
        if (library.Phrases.Any(p => p.Scene == scene && p.Style == style && p.Source == raw.Trim().Normalize()))
        {
            Heading.Text = Title = "更新记忆";
            SaveButton.Content = "确认更新";
        }
        Loaded += (_, _) => Preferred.Focus();
    }

    private void Save(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(Original.Text)) { Warning.Text = "请填写原话。"; return; }
        try
        {
            if (_library != null)
            {
                bool adding = ScopePicker.IsVisible;
                var scene = adding ? (Scene)ScenePicker.SelectedIndex : _scene;
                var mode = adding ? (StylePicker.SelectedIndex == 1 ? WritingStyle.Chat : WritingStyle.Natural) : _style;
                var next = _library.Remember(Original.Text, Preferred.Text, scene, mode);
                if (adding && next.Phrases.Length == _library.Phrases.Length)
                {
                    Warning.Text = "已有相同场景和模式的原话，请在个人记忆里点「修改」。";
                    return;
                }
                Updated = next;
            }
            DialogResult = true;
        }
        catch (ArgumentException ex) { Warning.Text = ex.Message; }
    }
}
