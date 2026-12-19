using System.Windows;
using System.Windows.Media;

namespace Keyless.App;

/// <summary>The resting ribbon needs no timer. While recording it follows the capture meter.</summary>
public sealed class VoiceRibbon : FrameworkElement
{
    private static readonly Pen Wave = CreatePen();
    private double _phase, _level;

    private static Pen CreatePen()
    {
        var brush = new LinearGradientBrush
        {
            StartPoint = new(0, .5), EndPoint = new(1, .5),
            GradientStops = new()
            {
                new(Color.FromArgb(86, 96, 158, 253), 0),
                new(Color.FromArgb(95, 135, 92, 246), .33),
                new(Color.FromArgb(82, 141, 90, 248), .68),
                new(Color.FromArgb(82, 241, 109, 192), 1)
            }
        };
        var pen = new Pen(brush, 1);
        pen.Freeze();
        return pen;
    }

    public void Push(float level)
    {
        if (!IsVisible || !SystemParameters.ClientAreaAnimation) return;
        _level = Math.Max(Math.Clamp(level, 0, 1), _level * .80);
        _phase += .09;
        InvalidateVisual();
    }

    public void Reset()
    {
        _level = _phase = 0;
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext drawingContext)
    {
        if (ActualWidth < 1 || ActualHeight < 1) return;
        var height = ActualHeight * (.31 + _level * .16);
        for (int i = 0; i < 28; i++)
        {
            var curve = new StreamGeometry();
            using (var path = curve.Open())
            {
                double t = i / 27d;
                for (int k = 0; k <= 156; k++)
                {
                    var x = k / 156d;
                    var d = Math.Abs(x * 2 - 1);
                    var y = Math.Sin(Math.PI * (1 - d) * .94 + .12) *
                        (.88 * Math.Sin(10.7 * d + t * 2.15 + _phase + (x > .5 ? .85 : 0))
                           + .45 * Math.Cos(5.5 * d - t * 3.9 + _phase));
                    var point = new Point(x * ActualWidth, ActualHeight * .5 + y * height);
                    if (k == 0) path.BeginFigure(point, false, false);
                    else path.LineTo(point, true, false);
                }
            }
            curve.Freeze();
            drawingContext.DrawGeometry(null, Wave, curve);
        }
    }
}
