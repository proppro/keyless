using System.Windows;
using System.Windows.Media;
using static System.Math;

namespace Keyless.App;

/// <summary>Idle voiceprint. The recording meter lives in the independent overlay.</summary>
public sealed class Voiceprint : FrameworkElement
{
    private double _time;
    private bool _dark;
    public void AdvanceIdle() { _time += .045; InvalidateVisual(); }
    public void SetTheme(bool dark) { _dark = dark; InvalidateVisual(); }

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        double phase = _time * .65;
        double p = Sin(phase) * .27;
        double scale = 94 * (1 + .021 * Sin(2 * phase));
        var pen = new Pen(new SolidColorBrush(_dark ? Color.FromArgb(226,247,248,250) : Color.FromArgb(218,17,19,21)), .92 / scale);
        pen.Freeze();
        var transform = Matrix.Identity;
        transform.Scale(scale, scale);
        transform.Rotate(-13);
        transform.Translate(ActualWidth / 2, ActualHeight / 2);
        dc.PushTransform(new MatrixTransform(transform));
        for (int j = 0; j < 42; j++)
        {
            double v = j / 41d;
            var path = new StreamGeometry();
            using (var g = path.Open())
            {
                for (int i = 0; i < 160; i++)
                {
                    double u = i * 2 * PI / 160;
                    double a = u + v * 1.78 + p;
                    double r = .69 + .148 * Cos(3*u + 1.92*v + p) + .06 * Sin(2*u + 4.5*v)
                        + .202 * Cos(2*u + 5*v - p) + .035 * Sin(5*u - 1.2*v + p);
                    var point = new Point(r*Cos(a) + .12*Sin(2*u - 4*v + p), r*Sin(a) + .11*Cos(3*u + 1.1*v - p));
                    if (i == 0) g.BeginFigure(point, false, true);
                    else g.LineTo(point, true, true);
                }
            }
            path.Freeze();
            dc.DrawGeometry(null, pen, path);
        }
        dc.Pop();
    }
}
