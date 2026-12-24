using System.Windows;
using System.Windows.Media;
using Keyless.Core;

namespace Keyless.App;

/// <summary>
/// Renders the 4 curated Keyless capsule waveform styles (01 Porcelain, 02 Ribbon, 06 Frosted, 08 Slim)
/// in White or Black tone.
/// Idle / no-audio behavior:
///   - 01 &amp; 02 show crisp calm dots (matching the classic resting meter)
///   - 06 &amp; 08 show a clean centered horizontal line
/// </summary>
public sealed class CapsuleVisual : FrameworkElement
{
    private static readonly (double alpha, double freq, double speed, double ampScale, double thickness)[] Layers =
    [
        (0.22, 0.075, 1.15, 1.05, 1.35),
        (0.48, 0.098, 1.65, 0.88, 1.50),
        (0.92, 0.122, 2.15, 0.72, 1.75)
    ];

    private readonly float[] _bars11 = new float[11];
    private readonly float[] _bars9 = new float[9];
    private float _peak, _energy;
    private double _phase;

    public CapsuleStyle StyleKind { get; set; } = CapsuleStyle.Porcelain01;
    public CapsuleColor Tone { get; set; } = CapsuleColor.White;

    public void Configure(CapsuleStyle style, CapsuleColor tone)
    {
        StyleKind = style;
        Tone = tone;
        InvalidateVisual();
    }

    public void Push(float level)
    {
        var clamped = Math.Clamp(level, 0f, 1f);
        // Gate tiny background noise so silence reliably returns to the clean idle state (dots or line).
        float active = clamped < 0.025f ? 0f : clamped;
        if (active == 0 && _peak == 0 && _energy == 0 &&
            !_bars11.AsSpan().ContainsAnyExcept(0f) && !_bars9.AsSpan().ContainsAnyExcept(0f)) return;
        _peak = Math.Max(active, _peak * 0.72f);
        if (_peak < 0.012f) _peak = 0f;
        _energy = _peak > _energy ? _energy + (_peak - _energy) * 0.45f : _energy * 0.80f;
        if (_energy < 0.012f) _energy = 0f;
        if (_energy > 0f) _phase += 0.20 + _energy * 0.16;

        ShiftSymmetric(_bars11, _peak);
        ShiftSymmetric(_bars9, _peak);
        InvalidateVisual();
    }

    public void Reset()
    {
        Array.Clear(_bars11);
        Array.Clear(_bars9);
        _peak = 0f;
        _energy = 0f;
        _phase = 0;
        InvalidateVisual();
    }

    private static void ShiftSymmetric(float[] samples, float center)
    {
        int mid = samples.Length / 2;
        for (int i = 0; i < mid; i++)
            samples[i] = samples[i + 1] * 0.86f;
        for (int i = samples.Length - 1; i > mid; i--)
            samples[i] = samples[i - 1] * 0.86f;
        samples[mid] = center;
        for (int i = 0; i < samples.Length; i++)
            if (samples[i] < 0.012f) samples[i] = 0f;
    }

    private Color InkColor => Tone == CapsuleColor.White
        ? Color.FromRgb(20, 21, 25)
        : Color.FromRgb(245, 246, 250);

    protected override void OnRender(DrawingContext dc)
    {
        if (ActualWidth <= 2 || ActualHeight <= 2) return;
        switch (StyleKind)
        {
            case CapsuleStyle.Companion:
            case CapsuleStyle.Porcelain01:
                DrawPorcelainBars(dc);
                break;
            case CapsuleStyle.Ribbon02:
                DrawFluidRibbon(dc);
                break;
            case CapsuleStyle.Frosted06:
                DrawFrostedBarsOrLine(dc);
                break;
            case CapsuleStyle.Slim08:
                DrawSlimHairlineWave(dc);
                break;
        }
    }

    // 01: Porcelain Pure — 11 symmetric rounded bars; silent = 11 calm dots
    private void DrawPorcelainBars(DrawingContext dc)
    {
        var brush = new SolidColorBrush(InkColor);
        brush.Freeze();
        int count = _bars11.Length;
        double step = ActualWidth / count;
        double width = StyleKind == CapsuleStyle.Companion ? 4.4 : Math.Clamp(step * 0.44, 2.2, 3.0);
        double minHeight = width; // Exact circular dots when silent!
        for (int i = 0; i < count; i++)
        {
            double env = 0.42 + 0.58 * Math.Sin(Math.PI * (i + 0.5) / count);
            double height = minHeight + _bars11[i] * env * Math.Max(0, ActualHeight - minHeight);
            if (StyleKind == CapsuleStyle.Companion)
                height = Math.Min(ActualHeight, height * (1 + .22 * Math.Cos(i * 2.4 + _phase)));
            dc.DrawRoundedRectangle(brush, null,
                new Rect((i + 0.5) * step - width / 2, (ActualHeight - height) / 2, width, height),
                width / 2, width / 2);
        }
    }

    // 02: Liquid Ribbon — silent = calm dots (matching current version); speaking = 3 layered silky ribbons
    private void DrawFluidRibbon(DrawingContext dc)
    {
        var c = InkColor;
        double w = ActualWidth, h = ActualHeight, cy = h / 2;

        // Cross-fade dots out cleanly as energy rises from 0.02 -> 0.12
        double dotOpacity = Math.Clamp(1.0 - (_energy - 0.02) / 0.10, 0.0, 1.0);
        if (dotOpacity > 0.02)
        {
            var dotBrush = new SolidColorBrush(Color.FromArgb((byte)(dotOpacity * 220), c.R, c.G, c.B));
            dotBrush.Freeze();
            int dots = 11;
            double step = w / dots;
            double d = Math.Clamp(step * 0.36, 2.2, 2.9);
            for (int i = 0; i < dots; i++)
                dc.DrawRoundedRectangle(dotBrush, null,
                    new Rect((i + 0.5) * step - d / 2, cy - d / 2, d, d), d / 2, d / 2);
        }

        double waveOpacity = Math.Clamp((_energy - 0.015) / 0.10, 0.0, 1.0);
        if (waveOpacity <= 0.02) return;

        double maxAmp = Math.Max(2, (h / 2) - 1.5) * Math.Min(1.0, 0.25 + _energy * 0.95);
        for (int idx = 0; idx < Layers.Length; idx++)
        {
            var (alpha, freq, speed, ampScale, thickness) = Layers[idx];
            var penBrush = new SolidColorBrush(Color.FromArgb((byte)(alpha * waveOpacity * 255), c.R, c.G, c.B));
            penBrush.Freeze();
            var pen = new Pen(penBrush, thickness) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
            pen.Freeze();

            var geo = new StreamGeometry();
            using (var g = geo.Open())
            {
                const int steps = 56;
                for (int s = 0; s <= steps; s++)
                {
                    double nx = s / (double)steps;
                    double x = nx * w;
                    double env = Math.Sin(nx * Math.PI);
                    double y = cy + Math.Sin(x * freq + _phase * speed + idx * 1.35) * maxAmp * ampScale * env;
                    var pt = new Point(x, y);
                    if (s == 0) g.BeginFigure(pt, false, false);
                    else g.LineTo(pt, true, false);
                }
            }
            geo.Freeze();
            dc.DrawGeometry(null, pen, geo);
        }
    }

    // 06: Frosted Glass — silent = crisp centered horizontal line; speaking = 9 translucent frosted bars
    private void DrawFrostedBarsOrLine(DrawingContext dc)
    {
        var c = InkColor;
        double w = ActualWidth, h = ActualHeight, cy = h / 2;

        double lineOpacity = Math.Clamp(1.0 - (_energy - 0.02) / 0.10, 0.0, 1.0);
        if (lineOpacity > 0.02)
        {
            var lineBrush = new SolidColorBrush(Color.FromArgb((byte)(lineOpacity * 175), c.R, c.G, c.B));
            lineBrush.Freeze();
            var pen = new Pen(lineBrush, 1.6) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
            pen.Freeze();
            double pad = w * 0.06;
            dc.DrawLine(pen, new Point(pad, cy), new Point(w - pad, cy));
        }

        double barsOpacity = Math.Clamp((_energy - 0.015) / 0.10, 0.0, 1.0);
        if (barsOpacity <= 0.02) return;

        var barBrush = new SolidColorBrush(Color.FromArgb((byte)(barsOpacity * 215), c.R, c.G, c.B));
        barBrush.Freeze();
        int count = _bars9.Length;
        double step = w / count;
        double width = Math.Clamp(step * 0.42, 2.4, 3.2);
        double minHeight = 2.6;
        for (int i = 0; i < count; i++)
        {
            double env = 0.45 + 0.55 * Math.Sin(Math.PI * (i + 0.5) / count);
            double height = minHeight + _bars9[i] * env * Math.Max(0, h - minHeight);
            dc.DrawRoundedRectangle(barBrush, null,
                new Rect((i + 0.5) * step - width / 2, (h - height) / 2, width, height),
                width / 2, width / 2);
        }
    }

    // 08: Hairline Slim — silent = crisp horizontal line; speaking = horizontal line itself oscillates smoothly!
    private void DrawSlimHairlineWave(DrawingContext dc)
    {
        var c = InkColor;
        double w = ActualWidth, h = ActualHeight, cy = h / 2;
        byte alpha = (byte)(_energy < 0.02 ? 175 : 235);
        var brush = new SolidColorBrush(Color.FromArgb(alpha, c.R, c.G, c.B));
        brush.Freeze();
        var pen = new Pen(brush, 1.55) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        pen.Freeze();

        double pad = w * 0.04;
        if (_energy < 0.02)
        {
            dc.DrawLine(pen, new Point(pad, cy), new Point(w - pad, cy));
            return;
        }

        double maxAmp = Math.Max(1.5, (h / 2) - 1.5) * Math.Min(1.0, _energy * 1.15);
        var geo = new StreamGeometry();
        using (var g = geo.Open())
        {
            const int steps = 54;
            for (int s = 0; s <= steps; s++)
            {
                double nx = s / (double)steps;
                double x = pad + nx * (w - pad * 2);
                double env = Math.Pow(Math.Sin(nx * Math.PI), 1.35);
                double y = cy + Math.Sin(x * 0.16 + _phase * 2.2) * maxAmp * env;
                var pt = new Point(x, y);
                if (s == 0) g.BeginFigure(pt, false, false);
                else g.LineTo(pt, true, false);
            }
        }
        geo.Freeze();
        dc.DrawGeometry(null, pen, geo);
    }
}
