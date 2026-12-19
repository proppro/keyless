using System.Windows;
using System.Windows.Media;

namespace Keyless.App;

/// <summary>A still contour at rest. Only redraw while the microphone is active and visible.</summary>
public sealed class Signal : FrameworkElement
{
    private double _level, _phase;
    private static readonly Pen Line = MakePen();

    private static Pen MakePen()
    {
        var brush = new LinearGradientBrush { StartPoint = new(0, .5), EndPoint = new(1, .5) };
        foreach (var (position, alpha, r, g, b) in new (double, byte, byte, byte, byte)[]
        {
            (0, 0, 123, 151, 240), (.12, 83, 114, 135, 237), (.37, 112, 113, 87, 227),
            (.66, 104, 124, 86, 222), (.88, 79, 176, 132, 229), (1, 0, 172, 137, 235)
        })
            brush.GradientStops.Add(new(Color.FromArgb(alpha, r, g, b), position));
        var pen = new Pen(brush, .9);
        pen.Freeze();
        return pen;
    }

    public void Update(float? level)
    {
        if (level == null) _phase = _level = 0;
        else if (IsVisible && SystemParameters.ClientAreaAnimation)
        {
            _level = Math.Max(Math.Clamp(level.Value, 0, 1), _level * .78);
            _phase += .11;
        }
        else return;
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        if (ActualHeight < 1 || ActualWidth < 1) return;
        var path = new StreamGeometry();
        using (var g = path.Open())
        {
            for (int j = 0; j < 15; j++)
            {
                double line = j / 14d;
                for (int i = 0; i <= 160; i++)
                {
                    double x = i / 160d;
                    var wave = Math.Sin(x * 22 + line * 2.1 + _phase) * .76 + Math.Cos(x * 10 - line * 3 - .6) * .35;
                    var amplitude = (25 + _level * 36) * Math.Pow(Math.Sin(Math.PI * x), .72);
                    Point point = new(x * ActualWidth, ActualHeight / 2 + wave * amplitude);
                    if (i == 0) g.BeginFigure(point, false, false);
                    else g.LineTo(point, true, false);
                }
            }
        }
        path.Freeze();
        dc.DrawGeometry(null, Line, path);
    }
}
