using System.Windows;
using System.Windows.Media;

namespace Keyless.App;

/// <summary>
/// Scheme 02 (Aura Glass) signature real-time 3-layer fluid silk ribbon gliding behind the hero trigger.
/// Gently breathes in translucent pearl-blue/ink at rest; blooms into radiant coral-rose silk when recording.
/// </summary>
public sealed class SilkRibbonCanvas : FrameworkElement
{
    private const int Steps = 96;
    private static readonly double[] Envelope = Enumerable.Range(0, Steps + 1)
        .Select(i => Math.Pow(Math.Sin(i / (double)Steps * Math.PI), 1.35)).ToArray();
    private readonly record struct Layer(Pen Pen, double Frequency, double Speed, double Offset, double Scale);
    private Layer[]? _layers;
    private double _phase;
    private double _level;
    private bool _recording;
    private bool _dark;

    public void SetTheme(bool dark)
    {
        if (_dark != dark) _layers = null;
        _dark = dark;
        InvalidateVisual();
    }

    public void Update(float? level)
    {
        if (_recording != level.HasValue) _layers = null;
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

    private Layer[] CreateLayers()
    {
        static Pen Stroke(Color color, double width)
        {
            var pen = new Pen(new SolidColorBrush(color), width)
                { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
            pen.Freeze();
            return pen;
        }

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

        return
        [
            new(Stroke(c1, 1.45), 0.015, 1.00, 0.0, 1.15),
            new(Stroke(c2, 1.75), 0.020, 1.35, 1.2, 0.90),
            new(Stroke(c3, 1.40), 0.025, 1.75, 2.4, 0.72)
        ];
    }

    protected override void OnRender(DrawingContext dc)
    {
        if (ActualWidth <= 4 || ActualHeight <= 4) return;
        double w = ActualWidth, h = ActualHeight, cy = h / 2;

        double ampBase = _recording ? (20 + _level * 36) : 13.5;
        _layers ??= CreateLayers();
        foreach (var (pen, freq, spd, phaseOff, ampScale) in _layers)
        {
            var geo = new StreamGeometry();
            using (var g = geo.Open())
            {
                for (int s = 0; s <= Steps; s++)
                {
                    double nx = s / (double)Steps;
                    double x = nx * w;
                    double env = Envelope[s];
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
