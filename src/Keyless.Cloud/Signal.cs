using System.Windows;
using System.Windows.Media;

namespace Keyless.App;

/// <summary>A still contour at rest. Only redraw while the microphone is active and visible.</summary>
public sealed class Signal : FrameworkElement
{
    private double _level, _phase;
    private static readonly Brush Idle = new SolidColorBrush(Color.FromRgb(74, 113, 220));
    private static readonly Brush Live = new SolidColorBrush(Color.FromRgb(212, 55, 75));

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
        double w = ActualWidth / 2, y = ActualHeight / 2;
        if (w < 80 || y < 1) return;
        for (int side = -1; side <= 1; side += 2)
        {
            for (int i = 0; i < 19; i++)
            {
                double x = w + side * (61 + i * (w - 66) / 18);
                double envelope = Math.Pow(1 - i / 19d, .65);
                double beat = Math.Sin(i * .83 + side * 1.25 + _phase);
                double height = 4 + envelope * (7 + (34 + _level * 62) * beat * beat);
                dc.PushOpacity(.14 + envelope * .73);
                dc.DrawRoundedRectangle(_phase == 0 ? Idle : Live, null,
                    new Rect(x - 1.8, y - height / 2, 3.6, height), 2, 2);
                dc.Pop();
            }
        }
    }
}
