using System.Windows;
using System.Windows.Media;

namespace Keyless.App;

/// <summary>
/// Scheme 02 (Aura Glass) signature real-time 3-layer fluid silk ribbon gliding behind the hero trigger.
/// Gently breathes in translucent pearl-blue/ink at rest; blooms into radiant coral-rose silk when recording.
/// </summary>
public sealed class SilkRibbonCanvas : FrameworkElement
{
    private double _phase;
    private double _level;
    private bool _recording;
    private bool _dark;

    public void SetTheme(bool dark)
    {
        _dark = dark;
        InvalidateVisual();
    }

    public void Update(float? level)
    {
        if (level == null)
        {
            _recording = false;
            _level = 0;
            _phase = 0.6;
        }
        else
        {
            _recording = true;
            var clamped = Math.Clamp(level.Value, 0f, 1f);
            _level = Math.Max(clamped, _level * 0.78);
            _phase += 0.14;
        }
        InvalidateVisual();
    }

    public void AdvanceIdle()
    {
        if (_recording) return;
        _phase += 0.032;
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        if (ActualWidth <= 4 || ActualHeight <= 4) return;
        double w = ActualWidth, h = ActualHeight, cy = h / 2;

        Color c1, c2, c3;
        if (_recording)
        {
            c1 = _dark ? Color.FromArgb(52, 244, 91, 105) : Color.FromArgb(42, 229, 69, 87);
            c2 = _dark ? Color.FromArgb(68, 251, 146, 60) : Color.FromArgb(66, 244, 114, 182);
            c3 = _dark ? Color.FromArgb(215, 244, 91, 105) : Color.FromArgb(186, 229, 69, 87);
        }
        else
        {
            c1 = _dark ? Color.FromArgb(22, 255, 255, 255) : Color.FromArgb(20, 14, 17, 23);
            c2 = _dark ? Color.FromArgb(52, 96, 165, 250) : Color.FromArgb(44, 59, 130, 246);
            c3 = _dark ? Color.FromArgb(72, 255, 255, 255) : Color.FromArgb(62, 14, 17, 23);
        }

        double ampBase = _recording ? (20 + _level * 36) : 13.5;
        (Color col, double freq, double spd, double phaseOff, double ampScale, double lw)[] layers =
        [
            (c1, 0.015, 1.00, 0.0, 1.15, 1.45),
            (c2, 0.020, 1.35, 1.2, 0.90, 1.75),
            (c3, 0.025, 1.75, 2.4, 0.72, 1.40)
        ];

        const int steps = 96;
        foreach (var (col, freq, spd, phaseOff, ampScale, lw) in layers)
        {
            var brush = new SolidColorBrush(col);
            brush.Freeze();
            var pen = new Pen(brush, lw) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
            pen.Freeze();

            var geo = new StreamGeometry();
            using (var g = geo.Open())
            {
                for (int s = 0; s <= steps; s++)
                {
                    double nx = s / (double)steps;
                    double x = nx * w;
                    double env = Math.Pow(Math.Sin(nx * Math.PI), 1.35);
                    double y = cy + Math.Sin(x * freq + _phase * spd + phaseOff) * ampBase * ampScale * env;
                    var pt = new Point(x, y);
                    if (s == 0) g.BeginFigure(pt, false, false);
                    else g.LineTo(pt, true, false);
                }
            }
            geo.Freeze();
            dc.DrawGeometry(null, pen, geo);
        }
    }
}
