using System.Windows;
using System.Windows.Media;

namespace Luozi.App;

/// <summary>The visible bars are measured microphone levels, with a short release time.</summary>
public sealed class LevelMeter : FrameworkElement
{
    private readonly float[] _samples = new float[31];
    public Brush Ink { get; set; } = new SolidColorBrush(Color.FromRgb(36, 81, 216));

    public void Push(float level)
    {
        Array.Copy(_samples, 1, _samples, 0, _samples.Length - 1);
        _samples[^1] = Math.Max(Math.Clamp(level, 0, 1), _samples[^2] * .72f);
        InvalidateVisual();
    }

    public void Reset()
    {
        Array.Clear(_samples);
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext drawingContext)
    {
        var step = ActualWidth / _samples.Length;
        var width = Math.Clamp(step * .57, 1.35, 4.2);
        for (int i = 0; i < _samples.Length; ++i)
        {
            double height = width + _samples[i] * Math.Max(0, ActualHeight - width);
            drawingContext.DrawRoundedRectangle(Ink, null,
                new Rect((i + .5) * step - width / 2, (ActualHeight - height) / 2, width, height),
                width / 2, width / 2);
        }
    }
}
