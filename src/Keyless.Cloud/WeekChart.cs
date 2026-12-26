using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Keyless.Core;

namespace Keyless.App;

// Seven readings, no chart runtime. The control keeps only the current snapshot;
// keyboard, pointer, and screen reader users get the same daily breakdown.
internal sealed class WeekChart : Control
{
    private const int Days = 7;
    private const double PaddingX = 34;
    private DictationStats? _stats;
    private int _index = Days - 1, _hover = -1;
    private TextBlock? _detail;
    private DrawingGroup? _chart;
    private Size _size;
    private double _scale;
    private readonly Point[] _points = new Point[Days];
    private int Selected => _hover >= 0 ? _hover : IsKeyboardFocused ? _index : -1;
    internal DateOnly Day(int index) => _stats!.Today.AddDays(index + 1 - Days);
    internal event Action<DateOnly>? OpenDate;

    public WeekChart()
    {
        Focusable = true;
        Cursor = Cursors.Hand;
        AutomationProperties.SetHelpText(this, "左右方向键切换日期，回车在日历中打开。");
    }

    protected override AutomationPeer OnCreateAutomationPeer() => new FrameworkElementAutomationPeer(this);

    internal void Update(DictationStats? data, TextBlock detail)
    {
        _chart = null;
        _stats = data;
        _detail = detail;
        _hover = -1;
        _index = Days - 1;
        UpdateCaption();
    }

    private void UpdateCaption()
    {
        if (_detail == null) return;
        if (_stats == null)
        {
            _detail.Text = "";
            ToolTip = null;
            AutomationProperties.SetName(this, "");
        }
        else
        {
            int i = Selected;
            var value = i < 0 ? _stats.Total(Days) : _stats[Day(i)];
            string text = i < 0 ? $"{value.Characters:N0} 字" :
                $"{Day(i):M 月 d 日}   {value.Characters:N0} 字  ·  {value.Sessions:N0} 次  ·  {value.Milliseconds / 60000d:0.#} 分钟";
            _detail.Text = text;
            AutomationProperties.SetName(this, i < 0 ? "近 7 天听写 " + text : text);
            ToolTip = i < 0 ? null : text;
        }
        InvalidateVisual();
    }

    protected override void OnPropertyChanged(DependencyPropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.Property == ForegroundProperty || e.Property == BackgroundProperty ||
            e.Property == BorderBrushProperty || e.Property == FontSizeProperty || e.Property == FontFamilyProperty)
        {
            _chart = null;
            InvalidateVisual();
        }
    }

    protected override void OnRender(DrawingContext dc)
    {
        if (_stats == null || ActualWidth < 2 * PaddingX || ActualHeight < 54) return;
        // Reuse the geometry and glyphs across page visits and pointer moves.
        double scale = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        if (_chart == null || RenderSize != _size || _scale != scale)
        {
            _size = RenderSize;
            _scale = scale;
            var layer = new DrawingGroup();
            using (var drawing = layer.Open()) DrawChart(drawing, _stats, scale);
            if (layer.CanFreeze) layer.Freeze();
            _chart = layer;
        }
        dc.DrawDrawing(_chart);
        if (Selected >= 0)
        {
            var point = _points[Selected];
            dc.DrawLine(new Pen(Foreground, 1), new Point(point.X, 6), new Point(point.X, ActualHeight - 31));
            dc.DrawEllipse(Foreground, new Pen(Background, 1.8), point, 4.8, 4.8);
        }
    }

    private void DrawChart(DrawingContext dc, DictationStats stats, double dpi)
    {
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize));
        double dx = (ActualWidth - 2 * PaddingX) / (Days - 1);
        double bottom = ActualHeight - 31;
        long peak = 1;
        for (int i = 0; i < Days; i++) peak = Math.Max(peak, stats[Day(i)].Characters);
        Point Position(int i) => new(PaddingX + dx * i, bottom - (bottom - 14) * stats[Day(i)].Characters / peak);

        var rule = new Pen(BorderBrush, 1);
        for (int row = 0; row <= 2; row++)
        {
            double y = Math.Round(14 + (bottom - 14) * row / 2) + .5;
            dc.DrawLine(rule, new Point(PaddingX, y), new Point(ActualWidth - PaddingX, y));
        }

        // Horizontal tangents prevent overshoot between adjacent measured values.
        var curve = new StreamGeometry();
        using (var path = curve.Open())
        {
            var previous = Position(0);
            path.BeginFigure(new Point(previous.X, bottom), true, false);
            path.LineTo(previous, false, false);
            for (int i = 1; i < Days; i++)
            {
                var point = Position(i);
                path.BezierTo(new Point(previous.X + .36 * dx, previous.Y),
                    new Point(point.X - .36 * dx, point.Y), point, true, true);
                previous = point;
            }
            path.LineTo(new Point(previous.X, bottom), false, false);
        }
        curve.Freeze();
        var color = ((SolidColorBrush)Foreground).Color;
        var wash = new LinearGradientBrush(Color.FromArgb(51, color.R, color.G, color.B),
            Color.FromArgb(3, color.R, color.G, color.B), 90);
        dc.DrawGeometry(wash, new Pen(Foreground, 2.4) { LineJoin = PenLineJoin.Round }, curve);

        var type = new Typeface(FontFamily, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
        var muted = (Brush)FindResource("MutedBrush");
        for (int i = 0; i < Days; i++)
        {
            bool selected = i == Days - 1;
            var point = _points[i] = Position(i);
            dc.DrawEllipse(selected ? Foreground : Background,
                new Pen(selected ? Background : Foreground, 1.8), point, selected ? 4.8 : 3.1, selected ? 4.8 : 3.1);
            string date = i == Days - 1 ? "今天" : Day(i).ToString("M.d", CultureInfo.InvariantCulture);
            var label = new FormattedText(date, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
                type, FontSize, selected ? Foreground : muted, dpi);
            dc.DrawText(label, new Point(Math.Round(point.X - label.Width / 2), bottom + 13));
        }
    }

    private int HitDay(Point pt) => Math.Clamp((int)Math.Round((pt.X - PaddingX) * (Days - 1) /
        Math.Max(1, ActualWidth - 2 * PaddingX)), 0, Days - 1);

    protected override void OnMouseMove(MouseEventArgs e)
    {
        int i = HitDay(e.GetPosition(this));
        if (i == _hover) return;
        _hover = i;
        UpdateCaption();
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        _hover = -1;
        UpdateCaption();
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        Focus();
        _index = HitDay(e.GetPosition(this));
        if (_stats != null) OpenDate?.Invoke(Day(_index));
        e.Handled = true;
    }

    protected override void OnIsKeyboardFocusedChanged(DependencyPropertyChangedEventArgs e)
    {
        base.OnIsKeyboardFocusedChanged(e);
        UpdateCaption();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (Keyboard.Modifiers != ModifierKeys.None || _stats == null) { base.OnKeyDown(e); return; }
        _hover = -1;
        switch (e.Key)
        {
            case Key.Left: _index = Math.Max(0, _index - 1); break;
            case Key.Right: _index = Math.Min(Days - 1, _index + 1); break;
            case Key.Home: _index = 0; break;
            case Key.End: _index = Days - 1; break;
            case Key.Enter: OpenDate?.Invoke(Day(_index)); break;
            default: base.OnKeyDown(e); return;
        }
        e.Handled = true;
        UpdateCaption();
    }
}
