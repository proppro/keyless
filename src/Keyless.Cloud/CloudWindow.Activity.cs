using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using Keyless.Core;

namespace Keyless.App;

public partial class CloudWindow
{
    // A tray session may span several days. Refresh when the user returns.
    private DateOnly _activityDate;
    private DictationStats? _visibleStats;
    private bool _visibleCollection, _showDays;
    private double _lastHomeHeight;

    private void RefreshActivity()
    {
        DateOnly today = DateOnly.FromDateTime(DateTime.Now);
        var stats = _statistics.Load(today);
        if (stats != null && ReferenceEquals(stats, _visibleStats) && _prefs.CollectStats == _visibleCollection) return;
        _visibleStats = stats;
        _visibleCollection = _prefs.CollectStats;
        var todayStats = stats?[today] ?? default;
        _activityDate = today;
        TodayCaption.Text = today.ToString("M 月 d 日  ·  dddd", CultureInfo.GetCultureInfo("zh-CN"));
        ActivityRows.Children.Clear();
        Week.Update(_prefs.CollectStats ? stats : null, WeekDetail);
        PresentActivity();
        DailyCount.Text = !_prefs.CollectStats ? "统计已关闭" : stats == null ? "统计暂不可用"
            : todayStats.Sessions == 0 ? "今天还没有听写" : $"今日  {todayStats.Characters:N0} 字";
        var elapsed = TimeSpan.FromMilliseconds(todayStats.Milliseconds);
        DailyTime.Text = _prefs.CollectStats && todayStats.Sessions > 0 ? $"{todayStats.Sessions:N0} 次   ·   " +
            (elapsed.TotalMinutes < 1 ? $"{elapsed.TotalSeconds:0} 秒" : $"{elapsed.TotalMinutes:0.#} 分钟") : "";
        if (!_prefs.CollectStats) { LastRun.Visibility = Visibility.Collapsed; LastRun.ToolTip = null; }
        Heat.Update(stats);
        TotalWords.Text = stats == null ? "—" : stats.Total(Heat.Counts.Length).Characters.ToString("N0");
    }

    private void RefreshDate(object? sender, EventArgs e)
    {
        var today = DateOnly.FromDateTime(DateTime.Now);
        if (_exiting || today == _activityDate) return;
        if (_chosenDay == _activityDate) _chosenDay = today;
        RefreshActivity();
        if (Personal) RefreshPersonalSummary();
        if (_activePage == "Stats") ShowStatistics();
    }

    // The composer grows first. On compact screens only hide complete activity rows.
    // A collapsed WPF page reports zero until the next arrange pass. Use the
    // last measured size while updating its data from settings or another page.
    private double HomeHeight => DictatePane.ActualHeight > 0 ? DictatePane.ActualHeight : _lastHomeHeight;
    private double DraftHeight(bool expanded) => expanded
        ? Math.Max(180, HomeHeight - 42)
        : Math.Clamp(Math.Round(HomeHeight * .355), 155, 320);

    private void FitActivity()
    {
        if (DictatePane.ActualHeight > 0) _lastHomeHeight = DictatePane.ActualHeight;
        double space = HomeHeight - Home.Height - DraftHeight(false) - 115;
        int rows = (int)(space / 47);
        Activity.Visibility = !_expanded && space >= (Week.Visibility == Visibility.Visible ? 82 : 47)
            ? Visibility.Visible : Visibility.Collapsed;
        foreach (FrameworkElement row in ActivityRows.Children)
            row.Visibility = rows-- > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OpenToday(object sender, RoutedEventArgs e) => OpenDay(DateOnly.FromDateTime(DateTime.Now));

    private void OpenDay(DateOnly day)
    {
        if (Busy) return;
        bool redraw = _chosenDay != day && _calendar != null;
        _chosenDay = day;
        var previous = _calendar;
        SelectPage("Personal");
        if (redraw && ReferenceEquals(previous, _calendar)) DrawMonth();
    }

    private void ToggleActivity(object sender, RoutedEventArgs e)
    {
        _showDays = !_showDays;
        PresentActivity();
        if (AnimateSpace) FadeIn(_showDays ? ActivityRows : Week);
    }

    private void PresentActivity()
    {
        bool available = _prefs.CollectStats && _visibleStats?.Total(30).Sessions > 0;
        bool trend = available && !_showDays && _visibleStats?.Total(7).Sessions > 0;
        SwitchActivity.Visibility = available && _visibleStats?.Total(7).Sessions > 0 ? Visibility.Visible : Visibility.Collapsed;
        SwitchActivity.ToolTip = trend ? "最近听写明细" : "近 7 天趋势";
        AutomationProperties.SetName(SwitchActivity, (string)SwitchActivity.ToolTip);
        ActivityIcon.Data = Geometry.Parse(trend
            ? "M1,3 H2 M5,3 H15 M1,8 H2 M5,8 H15 M1,13 H2 M5,13 H15"
            : "M1,12 L6,6 L10,10 L15,3");
        ActivityTitle.Text = trend ? "近 7 天" : "最近听写";
        Week.Visibility = WeekDetail.Visibility = trend ? Visibility.Visible : Visibility.Collapsed;
        ActivityRows.Visibility = trend ? Visibility.Collapsed : Visibility.Visible;
        if (!trend && ActivityRows.Children.Count == 0) DrawActivity(_visibleStats, _activityDate);
        FitActivity();
    }

    private void DrawActivity(DictationStats? stats, DateOnly today)
    {
        var dates = Enumerable.Range(0, 30).Select(i => today.AddDays(-i))
            .Where(d => stats?[d].Sessions > 0).Take(5).ToArray();
        if (!_prefs.CollectStats || dates.Length == 0 || stats == null)
        {
            ActivityRows.Children.Add(new TextBlock
            {
                Text = !_prefs.CollectStats ? "已暂停统计，可在「数据与隐私」中开启。"
                    : stats == null ? "暂时无法读取本机统计。" : "完成首次听写后，这里会显示每天的字数。",
                Style = (Style)FindResource("DetailLine"), Margin = new Thickness(2, 8, 0, 0)
            });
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
    }
}
