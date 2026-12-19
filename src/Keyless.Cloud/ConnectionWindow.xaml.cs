using System.Windows;
using Keyless.Core;

namespace Keyless.App;

public partial class ConnectionWindow : Window
{
    private readonly Connection? _old;
    private readonly ConnectionStore _store;
    private bool _loaded;
    internal Connection? Selected { get; private set; }
    internal bool Saved => Selected != null && Persist.IsChecked == true;
    private bool IsQwen => Qwen.IsChecked == true;
    private TextProvider TextService => DeepSeek.IsChecked == true ? TextProvider.DeepSeek :
        Gpt.IsChecked == true ? TextProvider.OpenAI : TextProvider.None;
    private bool ReuseSpeech => _old != null && _old.Qwen == IsQwen;
    private bool ReuseText => _old != null && _old.Text == TextService && _old.TextKey.Length > 0;

    internal ConnectionWindow(ConnectionStore store, Connection? current, bool persisted)
    {
        InitializeComponent();
        MaxHeight = SystemParameters.WorkArea.Height - 16;
        _store = store;
        _old = current;
        (current?.Qwen == true ? Qwen : OpenAi).IsChecked = true;
        Workspace.Text = current?.Workspace ?? "";
        (current?.Text switch { TextProvider.OpenAI => Gpt, TextProvider.DeepSeek => DeepSeek, _ => NoText }).IsChecked = true;
        More.IsExpanded = TextService != TextProvider.None;
        Automatic.IsChecked = current?.Automatic == true;
        Persist.IsChecked = persisted;
        Forget.Visibility = current != null || persisted ? Visibility.Visible : Visibility.Collapsed;
        _loaded = true;
        Refresh();
        Loaded += (_, _) => { if (current == null) SpeechKey.Focus(); };
    }

    private void ProviderChanged(object sender, RoutedEventArgs e)
    {
        if (!_loaded) return;
        if (sender == Qwen || sender == OpenAi) SpeechKey.Clear();
        TextKey.Clear();
        Automatic.IsChecked = false;
        Warning.Text = "";
        Refresh();
    }

    private void Refresh()
    {
        WorkspaceRow.Visibility = IsQwen ? Visibility.Visible : Visibility.Collapsed;
        SpeechLabel.Text = "API Key" + (ReuseSpeech ? " · 留空沿用" : "");
        Privacy.Text = IsQwen ? "录音时将音频实时发送给千问，按用量计费。" : "结束录音后将音频发送给 OpenAI，按用量计费。";
        TextOptions.Visibility = TextService != TextProvider.None ? Visibility.Visible : Visibility.Collapsed;
        bool same = !IsQwen && TextService == TextProvider.OpenAI;
        TextKeyRow.Visibility = !same && TextService != TextProvider.None ? Visibility.Visible : Visibility.Collapsed;
        TextLabel.Text = TextService + " API Key" + (ReuseText ? " · 留空沿用" : "");
        TextHint.Text = (same ? "使用上方的 OpenAI 密钥。" : "") + "未勾选时仅手动整理。草稿可能含词典写法。";
    }

    private void Clear(object sender, RoutedEventArgs e)
    {
        if (MessageBox.Show(this, "断开服务并删除已保存的密钥？", "Keyless",
            MessageBoxButton.OKCancel, MessageBoxImage.Question, MessageBoxResult.Cancel) == MessageBoxResult.OK)
            Commit(null);
    }

    private void Apply(object sender, RoutedEventArgs e)
    {
        if (ReuseSpeech && IsQwen && SpeechKey.Password.Length == 0 && Workspace.Text.Trim() != _old!.Workspace)
        {
            Warning.Text = "切换业务空间时请重新输入密钥。";
            return;
        }
        Commit(new Connection
        {
            Qwen = IsQwen, Workspace = IsQwen ? Workspace.Text.Trim() : "",
            SpeechKey = ReuseSpeech && SpeechKey.Password.Length == 0 ? _old!.SpeechKey : SpeechKey.Password.Trim(),
            Text = TextService, Automatic = TextService != TextProvider.None && Automatic.IsChecked == true,
            TextKey = TextKeyRow.Visibility != Visibility.Visible ? "" :
                ReuseText && TextKey.Password.Length == 0 ? _old!.TextKey : TextKey.Password.Trim()
        });
    }

    private void Commit(Connection? connection)
    {
        try
        {
            connection?.Validate();
            _store.Write(Persist.IsChecked == true ? connection : null);
            Selected = connection;
            SpeechKey.Clear();
            TextKey.Clear();
            DialogResult = true;
        }
        catch (ArgumentException ex) { Warning.Text = ex.Message; }
        catch (Exception ex) when (ConnectionStore.StorageError(ex)) { Warning.Text = "无法更新密钥，请检查 Windows 账户权限。"; }
    }
}
