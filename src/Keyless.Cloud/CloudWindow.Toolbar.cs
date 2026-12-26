using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace Keyless.App;

public partial class CloudWindow
{
    private readonly List<(string Page, string Tab)> _history = [("Dictate", "Input")];
    private int _historyIndex;
    private bool _openingPage, _navigating;

    private void VisitPage(string page, string tab)
    {
        if (page == "Lexicon" && tab == "Input") tab = Library.LexBookView.Visibility == Visibility.Visible ? "Book" : "Chat";
        if (!_navigating && _history[_historyIndex] != (page, tab))
        {
            _history.RemoveRange(_historyIndex + 1, _history.Count - _historyIndex - 1);
            _history.Add((page, tab));
            if (_history.Count > 64) _history.RemoveAt(0);
            _historyIndex = _history.Count - 1;
        }
        SettingsBack.IsEnabled = _historyIndex > 0;
        GoNext.IsEnabled = _historyIndex + 1 < _history.Count;
        LocationLabel.Text = page switch
        {
            "Personal" => "个人主页", "Stats" => "统计", "Lexicon" => tab == "Book" ? "词典" : "记忆",
            "Capsule" => "录音胶囊", "PlanAccount" => "ChatGPT 账号", "Settings" => "设置", _ => "听写"
        };
        SetPool(false, false);
    }

    private void GoBack(object sender, RoutedEventArgs e) => StepPage(-1);
    private void GoForward(object sender, RoutedEventArgs e) => StepPage(1);

    private void StepPage(int delta)
    {
        int index = _historyIndex + delta;
        if (Busy || index < 0 || index >= _history.Count) return;
        _navigating = true;
        try
        {
            var (page, tab) = _history[_historyIndex = index];
            SelectPage(page, tab);
        }
        finally { _navigating = false; }
    }

    private void AnimatePopup(object? sender, EventArgs e)
    {
        if (sender is Popup { Child: FrameworkElement element } popup) Reveal(element, popup.Placement == PlacementMode.Top);
    }

    private void Reveal(FrameworkElement element, bool fromBelow = false)
    {
        if (!AnimateSpace) return;
        var offset = new TranslateTransform();
        element.RenderTransform = offset;
        offset.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(fromBelow ? 4 : -4, 0, TimeSpan.FromMilliseconds(155))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }, FillBehavior = FillBehavior.Stop
        });
        element.BeginAnimation(OpacityProperty, new DoubleAnimation(.84, 1, TimeSpan.FromMilliseconds(110))
            { FillBehavior = FillBehavior.Stop });
    }

    private void AnimateSwitch(object sender, RoutedEventArgs e)
    {
        if (e.OriginalSource is not CheckBox { IsVisible: true } box || !AnimateSpace ||
            box.Template?.FindName("Thumb", box) is not System.Windows.Shapes.Ellipse thumb ||
            box.Template.FindName("Track", box) is not Border track) return;
        double distance = Math.Max(0, track.ActualWidth - thumb.ActualWidth - 4);
        var slide = new TranslateTransform();
        thumb.RenderTransform = slide;
        slide.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(
            box.IsChecked == true ? -distance : distance, 0, TimeSpan.FromMilliseconds(170))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
            FillBehavior = FillBehavior.Stop
        });
    }

    private void DismissRoutes(object sender, MouseButtonEventArgs e)
    {
        if (ModelCard.IsVisible && !ModelCard.IsMouseOver && !Routes.IsMouseOver) SetPool(false, false);
    }
}
