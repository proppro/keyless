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
            SaveButton.Content = "更新记忆";
        Loaded += (_, _) => Preferred.Focus();
    }

    private void Save(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(Original.Text)) { Warning.Text = "请填写原话。"; return; }
        try
        {
            Updated = _library?.Remember(Original.Text, Preferred.Text, _scene, _style);
            DialogResult = true;
        }
        catch (ArgumentException ex) { Warning.Text = ex.Message; }
    }
}
