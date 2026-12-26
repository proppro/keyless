using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Keyless.Core;

namespace Keyless.App;

// Sidebar and personal summaries use the same 30 local dates and peak.
internal sealed class DailyBars : Control
{
    private readonly long[] _counts = new long[30];
    private DateOnly _today;
    private double _peak;
    private int _hover = -1;
    internal ReadOnlySpan<long> Counts => _counts;
    internal int ActiveDays { get; private set; }

    public DailyBars() => Focusable = false;

    internal void Update(DictationStats? data)
    {
        _today = data?.Today ?? DateOnly.FromDateTime(DateTime.Now);
        _hover = -1;
        ToolTip = null;
        ActiveDays = 0;
        _peak = 1;
        for (int i = 0; i < _counts.Length; i++)
        {
            var day = data?[Day(i)] ?? default;
            _counts[i] = day.Characters;
            if (day.Sessions > 0) ActiveDays++;
            _peak = Math.Max(_peak, day.Characters);
        }
        InvalidateVisual();
    }

    private DateOnly Day(int i) => _today.AddDays(i + 1 - _counts.Length);

    protected override void OnPropertyChanged(DependencyPropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.Property == ForegroundProperty || e.Property == BackgroundProperty) InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        if (ActualWidth <= 0 || ActualHeight < 4 || _peak == 0) return;
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize));
        double step = ActualWidth / _counts.Length;
        double width = Math.Max(1, step * .68);
        for (int i = 0; i < _counts.Length; i++)
        {
            double ratio = _counts[i] / _peak;
            double height = 3 + Math.Round((ActualHeight - 3) * ratio);
            if (ratio > 0) dc.PushOpacity(.45 + .55 * ratio);
            double left = step * (i + .5) - width / 2;
            dc.DrawRoundedRectangle(ratio > 0 ? Foreground : Background, null,
                new Rect(left, ActualHeight - height, width, height), 2.5, 2.5);
            if (ratio > 0) dc.Pop();
        }
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (ActualWidth <= 0 || _peak == 0) return;
        int i = Math.Clamp((int)(e.GetPosition(this).X * _counts.Length / ActualWidth), 0, _counts.Length - 1);
        if (i == _hover) return;
        _hover = i;
        ToolTip = $"{Day(i):M 月 d 日}  ·  {_counts[i]:N0} 字";
    }
}
