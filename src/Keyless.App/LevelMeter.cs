using System.Windows;
using System.Windows.Media;

namespace Keyless.App;

/// <summary>The visible bars are measured microphone levels, with a short release time.</summary>
public sealed class LevelMeter : FrameworkElement
{
    private float[] _samples = new float[21];
    private float _peak;

    public Brush Ink { get; set; } = new SolidColorBrush(Color.FromRgb(17, 17, 17));
    public bool Symmetric { get; set; } = true;

    public int BarCount
    {
        get => _samples.Length;
        set
        {
            var count = Math.Clamp(value, 5, 41);
            if (count == _samples.Length) return;
            _samples = new float[count];
            InvalidateVisual();
        }
    }

    public void Push(float level)
    {
        var clamped = Math.Clamp(level, 0, 1);
        _peak = Math.Max(clamped, _peak * .74f);
        if (Symmetric)
        {
            int mid = _samples.Length / 2;
            for (int i = 0; i < mid; ++i)
                _samples[i] = _samples[i + 1] * .88f;
            for (int i = _samples.Length - 1; i > mid; --i)
                _samples[i] = _samples[i - 1] * .88f;
            _samples[mid] = _peak;
        }
        else
        {
            Array.Copy(_samples, 1, _samples, 0, _samples.Length - 1);
            _samples[^1] = Math.Max(clamped, _samples[^2] * .72f);
        }
        InvalidateVisual();
    }

    public void Reset()
    {
        Array.Clear(_samples);
        _peak = 0;
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext drawingContext)
    {
        if (ActualWidth <= 0 || ActualHeight <= 0 || _samples.Length == 0) return;
        int count = _samples.Length;
        var step = ActualWidth / count;
        var width = Math.Clamp(step * .46, 2.0, 3.4);
        var minHeight = Math.Max(width * 1.15, 3.0);
        for (int i = 0; i < count; ++i)
        {
            double envelope = Symmetric ? 0.42 + 0.58 * Math.Sin(Math.PI * (i + 0.5) / count) : 1.0;
            double value = _samples[i] * envelope;
            double height = minHeight + value * Math.Max(0, ActualHeight - minHeight);
            drawingContext.DrawRoundedRectangle(Ink, null,
                new Rect((i + .5) * step - width / 2, (ActualHeight - height) / 2, width, height),
                width / 2, width / 2);
        }
    }
}
