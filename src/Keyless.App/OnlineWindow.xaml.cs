using System.Windows;
using Keyless.Core;

namespace Keyless.App;

internal sealed record OnlineOptions(QwenRealtime? Speech = null, OnlinePolish? Polish = null, bool Automatic = false)
{
    public bool SendsDraft(WritingStyle style, bool cleanup) =>
        Polish != null && Automatic && cleanup && style != WritingStyle.Verbatim;
}

public partial class OnlineWindow : Window
{
    private readonly OnlineOptions _previous;
    internal OnlineOptions Options { get; private set; } = new();

    internal OnlineWindow(OnlineOptions current)
    {
        _previous = current;
        InitializeComponent();
        MaxHeight = Math.Max(MinHeight, SystemParameters.WorkArea.Height - 30);
        Workspace.Text = current.Speech?.Workspace ?? "";
        SendTerms.IsChecked = current.Speech?.ShareWords == true;
        UseQwen.IsChecked = current.Speech != null;
        Provider.SelectedIndex = (int)(current.Polish?.Provider ?? TextProvider.None);
        Automatic.IsChecked = current.Automatic;
        Refresh();
    }

    private void Changed(object sender, RoutedEventArgs e)
    {
        if (!IsInitialized) return;
        if (sender == Provider)
        {
            TextKey.Clear();
            Automatic.IsChecked = false;
        }
        Refresh();
    }

    private void Refresh()
    {
        VoiceOptions.Visibility = UseQwen.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        TextOptions.Visibility = Provider.SelectedIndex > 0 ? Visibility.Visible : Visibility.Collapsed;
        bool reuse = _previous.Polish != null && Provider.SelectedIndex == (int)_previous.Polish.Provider;
        KeyLabel.Text = reuse ? "API 密钥（留空沿用当前密钥）" : "API 密钥";
        QwenLabel.Text = _previous.Speech != null ? "千问 API 密钥（留空沿用当前配置）" : "千问 API 密钥";
        Height = Math.Min(MaxHeight, 414 + (UseQwen.IsChecked == true ? 164 : 0) + (Provider.SelectedIndex > 0 ? 134 : 0));
    }

    private void Disable(object sender, RoutedEventArgs e) => DialogResult = true;

    private void Accept(object sender, RoutedEventArgs e)
    {
        try
        {
            QwenRealtime? speech = null;
            if (UseQwen.IsChecked == true)
            {
                if (_previous.Speech is { } old && QwenKey.Password.Length == 0)
                {
                    if (old.Workspace != Workspace.Text.Trim() || old.ShareWords != (SendTerms.IsChecked == true))
                        throw new ArgumentException("修改业务空间或热词分享后，请重新填写千问密钥。");
                    speech = old;
                }
                else speech = new QwenRealtime(Workspace.Text, QwenKey.Password, SendTerms.IsChecked == true);
            }
            var provider = (TextProvider)Provider.SelectedIndex;
            OnlinePolish? polish = provider == TextProvider.None ? null :
                _previous.Polish?.Provider == provider && TextKey.Password.Length == 0
                    ? _previous.Polish : new OnlinePolish(provider, TextKey.Password);
            Options = new(speech, polish, polish != null && Automatic.IsChecked == true);
            DialogResult = true;
        }
        catch (ArgumentException ex) { Error.Text = ex.Message; }
    }
}
