using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Keyless.Core;

namespace Keyless.App;

// One retained drawing and one tab stop for a year of data. The same index is
// used for painting, pointer hit testing, keyboard navigation and accessible text.
internal sealed class ActivityMap : Control
{
    internal const int Weeks = 53;
    private const int Days = 365;
    private const int Rows = 7;
    private DictationStats? _stats;
    private readonly byte[] _levels = new byte[Days];
    private int _offset, _cursor = Days - 1, _hover = -1;
    private TextBlock? _caption;
    private string _summary = "";

    internal int FirstSlot => _offset;
    internal int LastSlot => _offset + Days - 1;
    internal int SelectedSlot => _offset + _cursor;

    public ActivityMap()
    {
        Focusable = true;
        AutomationProperties.SetHelpText(this, "方向键按天或周查看，Home 和 End 跳到首日和今天");
    }

    protected override AutomationPeer OnCreateAutomationPeer() => new FrameworkElementAutomationPeer(this);

    internal void Update(DictationStats stats, TextBlock caption, string summary)
    {
        _stats = stats;
        _caption = caption;
        _summary = summary;
        _offset = ((int)stats.Today.AddDays(1 - Days).DayOfWeek + 6) % Rows;
        _cursor = Days - 1;
        _hover = -1;
        for (int i = 0; i < Days; i++)
            _levels[i] = stats[stats.Today.AddDays(i + 1 - Days)].Characters switch
                { 0 => 0, < 100 => 1, < 500 => 2, < 1500 => 3, _ => 4 };
        Describe();
    }

    private void Describe()
    {
        if (_stats == null || _caption == null) return;
        int index = _hover >= 0 ? _hover : IsKeyboardFocused ? _cursor : -1;
        string message = _summary;
        if (index >= 0)
        {
            var date = _stats.Today.AddDays(index + 1 - Days);
            var day = _stats[date];
            message = $"{date:yyyy年M月d日}    {day.Characters:N0} 字  ·  {day.Sessions} 次";
        }
        _caption.Text = message;
        AutomationProperties.SetName(this, message);
        ToolTip = index >= 0 ? message : null;
        InvalidateVisual();
    }

    protected override void OnPropertyChanged(DependencyPropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.Property == ForegroundProperty || e.Property == BackgroundProperty) InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        if (_stats == null || ActualWidth <= 0 || ActualHeight <= 0) return;
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize));
        double dx = ActualWidth / Weeks, dy = ActualHeight / Rows;
        var outline = new Pen((Brush)FindResource("InkBrush"), 1.25);
        int selected = _hover >= 0 ? _hover : IsKeyboardFocused ? _cursor : -1;
        // Batch equal-opacity cells so each shade needs a single drawing state.
        for (int level = 0; level <= 4; level++)
        {
            if (level > 0) dc.PushOpacity(level * .25);
            for (int i = 0; i < Days; i++)
            {
                if (_levels[i] != level) continue;
                int slot = _offset + i;
                int x = slot / Rows, y = slot % Rows;
                double left = Math.Round(x * dx), top = Math.Round(y * dy);
                var rect = new Rect(left + 1, top + 1,
                    Math.Max(0, Math.Round((x + 1) * dx) - left - 2),
                    Math.Max(0, Math.Round((y + 1) * dy) - top - 2));
                dc.DrawRoundedRectangle(level == 0 ? Background : Foreground, null, rect, 2.5, 2.5);
            }
            if (level > 0) dc.Pop();
        }
        if (selected < 0) return;
        int cell = _offset + selected;
        dc.DrawRoundedRectangle(null, outline, new Rect(cell / Rows * dx + .6, cell % Rows * dy + .6,
            Math.Max(0, dx - 1.2), Math.Max(0, dy - 1.2)), 3, 3);
    }

    private void Hover(int index)
    {
        if (index == _hover) return;
        _hover = index;
        Describe();
    }

    internal int HitDay(Point point)
    {
        if (point.X < 0 || point.X >= ActualWidth || point.Y < 0 || point.Y >= ActualHeight) return -1;
        int column = (int)(point.X * Weeks / ActualWidth);
        int row = (int)(point.Y * Rows / ActualHeight);
        int day = column * Rows + row - _offset;
        return day is >= 0 and < Days ? day : -1;
    }

    protected override void OnMouseMove(MouseEventArgs e) => Hover(HitDay(e.GetPosition(this)));
    protected override void OnMouseLeave(MouseEventArgs e) => Hover(-1);

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        int index = HitDay(e.GetPosition(this));
        if (index < 0) return;
        _cursor = index;
        Focus();
        Hover(index);
        e.Handled = true;
    }

    protected override void OnIsKeyboardFocusedChanged(DependencyPropertyChangedEventArgs e)
    {
        base.OnIsKeyboardFocusedChanged(e);
        Describe();
    }

    internal bool Navigate(Key key)
    {
        int next = key switch
        {
            Key.Left => _cursor - 7, Key.Right => _cursor + 7,
            Key.Up => _cursor - 1, Key.Down => _cursor + 1,
            Key.Home => 0, Key.End => Days - 1,
            _ => int.MinValue
        };
        if (next == int.MinValue) return false;
        _hover = -1;
        _cursor = Math.Clamp(next, 0, Days - 1);
        Describe();
        return true;
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (Keyboard.Modifiers == ModifierKeys.None && Navigate(e.Key)) e.Handled = true;
        else base.OnKeyDown(e);
    }
}
