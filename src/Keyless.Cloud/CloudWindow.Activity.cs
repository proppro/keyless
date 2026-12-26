using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using Keyless.Core;

namespace Keyless.App;

public partial class CloudWindow
{
    // A tray session may span several days. Refresh when the user returns.
    private DateOnly _activityDate;

    private void RefreshDate(object? sender, EventArgs e)
    {
        var today = DateOnly.FromDateTime(DateTime.Now);
        if (_exiting || today == _activityDate) return;
        if (_chosenDay == _activityDate) _chosenDay = today;
        RefreshPool();
        if (Personal) RefreshPersonalSummary();
        if (_activePage == "Stats") ShowStatistics();
    }

    // The composer grows first. On compact screens only hide complete activity rows.
    private double DraftHeight(bool expanded) => expanded
        ? Math.Max(180, DictatePane.ActualHeight - 42)
        : Math.Clamp(Math.Round(DictatePane.ActualHeight * .355), 155, 320);

    private void FitActivity()
    {
        double space = DictatePane.ActualHeight - Home.Height - DraftHeight(false) - 98;
        int rows = (int)(space / 47);
        Activity.Visibility = !_expanded && rows > 0 ? Visibility.Visible : Visibility.Collapsed;
        foreach (FrameworkElement row in ActivityRows.Children)
            row.Visibility = rows-- > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void DrawActivity(DictationStats? stats, DateOnly today)
    {
        _activityDate = today;
        TodayCaption.Text = today.ToString("M 月 d 日  ·  dddd", CultureInfo.GetCultureInfo("zh-CN"));
        ActivityRows.Children.Clear();
        var dates = Enumerable.Range(0, 30).Select(i => today.AddDays(-i))
            .Where(d => stats?[d].Sessions > 0).Take(5).ToArray();
        if (!_prefs.CollectStats || dates.Length == 0 || stats == null)
        {
            ActivityRows.Children.Add(new TextBlock
            {
                Text = !_prefs.CollectStats ? "已暂停记录。可在「数据与隐私」中开启。"
                    : stats == null ? "暂时无法读取本机统计。" : "完成听写后，这里会按天汇总次数、时长和字数。",
                Style = (Style)FindResource("DetailLine"), Margin = new Thickness(2, 8, 0, 0)
            });
            FitActivity();
            return;
        }

        double peak = Math.Max(1, dates.Max(d => stats[d].Characters));
        foreach (var date in dates)
        {
            var day = stats[date];
            var time = TimeSpan.FromMilliseconds(day.Milliseconds);
            string duration = time.TotalMinutes >= 60 ? $"{time.TotalHours:0.#} 小时"
                : time.TotalMinutes >= 1 ? $"{time.TotalMinutes:0.#} 分钟" : $"{time.TotalSeconds:0} 秒";
            var row = new Grid { Height = 47, Margin = new Thickness(2, 0, 6, 0) };
            foreach (double width in new[] { 90d, 78, 92, 0, 102 })
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = width == 0 ? new GridLength(1, GridUnitType.Star) : new GridLength(width) });
            void Label(string text, int column, bool quiet = false)
            {
                var label = new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center,
                    FontWeight = column == 4 ? FontWeights.SemiBold : FontWeights.Normal,
                    HorizontalAlignment = column == 4 ? HorizontalAlignment.Right : HorizontalAlignment.Left };
                label.SetResourceReference(ForegroundProperty, quiet ? "MutedBrush" : "InkBrush");
                Grid.SetColumn(label, column);
                row.Children.Add(label);
            }

            Label(date == today ? "今天" : date == today.AddDays(-1) ? "昨天" : date.ToString("M 月 d 日"), 0);
            Label($"{day.Sessions:N0} 次", 1, true);
            Label(duration, 2, true);
            var bar = new ProgressBar { Maximum = peak, Value = day.Characters, Height = 5, IsHitTestVisible = false,
                VerticalAlignment = VerticalAlignment.Center, Style = (Style)FindResource("CostTrack"), Opacity = date == today ? 1 : .63 };
            bar.SetResourceReference(ForegroundProperty, "MeterBrush");
            Grid.SetColumn(bar, 3);
            row.Children.Add(bar);
            Label($"{day.Characters:N0} 字", 4);
            var edge = new Border { BorderThickness = new Thickness(0, 1, 0, 0), Child = row, Height = 47 };
            edge.SetResourceReference(BorderBrushProperty, "BorderBrush");
            ActivityRows.Children.Add(edge);
        }
        FitActivity();
    }
}
