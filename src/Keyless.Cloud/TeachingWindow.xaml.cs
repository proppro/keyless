using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Keyless.Core;

namespace Keyless.App;

public partial class TeachingWindow : Window
{
    private readonly TeachingSession _coach;

    internal TeachingWindow(Preferences settings, Func<Preferences, string?> save, string before = "", string after = "")
    {
        InitializeComponent();
        _coach = new TeachingSession(settings, save);
        Reply(_coach.TeachEdit(before, after));
        Loaded += (_, _) => Message.Focus();
    }

    private void Append(string text, bool mine)
    {
        var bubble = new Border
        {
            MaxWidth = 332,
            Background = (Brush)FindResource(mine ? "Selection" : "Wash"),
            HorizontalAlignment = mine ? HorizontalAlignment.Right : HorizontalAlignment.Left,
            CornerRadius = mine ? new CornerRadius(15, 15, 4, 15) : new CornerRadius(15, 15, 15, 4),
            Padding = new Thickness(14, 10, 14, 10),
            Margin = new Thickness(0, 0, 0, 12),
            Child = new TextBlock
            {
                Text = text, TextWrapping = TextWrapping.Wrap, LineHeight = 22, FontSize = 14,
                Foreground = (Brush)FindResource(mine ? "DeepBlue" : "Ink")
            }
        };
        Thread.Children.Add(bubble);
        if (Thread.Children.Count > 80) Thread.Children.RemoveAt(0);
    }

    private void Reply(string text)
    {
        Append(text, false);
        Decision.Visibility = _coach.Pending ? Visibility.Visible : Visibility.Collapsed;
        Share.IsChecked = false;
        Share.Visibility = _coach.OptionalNames.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        ShareLabel.Text = "同时发给千问作为热词  " + string.Join("、", _coach.OptionalNames);
        Review.Content = $"查看记忆 · {_coach.Count}";
        Scroll.ScrollToEnd();
        Message.Focus();
    }

    private void Changed(object sender, TextChangedEventArgs e)
    {
        if (Hint != null) Hint.Visibility = Message.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void MessageKey(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        e.Handled = true;
        Submit();
    }

    internal void Submit()
    {
        var text = Message.Text.Trim();
        if (text.Length == 0) return;
        Append(text, true);
        Message.Clear();
        if (_coach.Pending && text is "确认" or "好" or "好的" or "记住" or "对" or "保存" or "是的")
            Reply(_coach.Confirm(Share.IsChecked == true));
        else Reply(_coach.Say(text));
    }

    internal void AcceptProposal() => Reply(_coach.Confirm(Share.IsChecked == true));
    private void ConfirmClick(object sender, RoutedEventArgs e) => AcceptProposal();
    private void CancelClick(object sender, RoutedEventArgs e) => Reply(_coach.Cancel());
    private void SendClick(object sender, RoutedEventArgs e) => Submit();
    private void ReviewClick(object sender, RoutedEventArgs e) => Reply(_coach.Say("查看"));
    private void CloseClick(object sender, RoutedEventArgs e) => Close();
}
