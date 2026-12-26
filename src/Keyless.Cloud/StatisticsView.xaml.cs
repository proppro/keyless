using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using Keyless.Core;

namespace Keyless.App;

public partial class StatisticsView : UserControl
{
    private DictationStats? _data;
    private int Period => Week.IsChecked == true ? 7 : Quarter.IsChecked == true ? 90 : 30;

    public StatisticsView() => InitializeComponent();

    internal void Refresh(DictationStats? stats, bool enabled)
    {
        Message.Text = stats == null ? "无法读取本机统计，原文件已保留。"
            : !enabled ? "已暂停记录，可在设置的「数据与隐私」中开启。" : "";
        Message.Visibility = Message.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        var data = _data = stats ?? new DictationStats(new Dictionary<DateOnly, DictationDay>(), DateOnly.FromDateTime(DateTime.Now));
        DrawTrend(data);
        DrawCalendar(data);
        Scroll.ScrollToTop();
    }

    private void ChangePeriod(object sender, RoutedEventArgs e)
    {
        if (_data != null) DrawTrend(_data);
    }

    private static void TimeValue(TextBlock value, TextBlock unit, double minutes)
    {
        (value.Text, unit.Text) = minutes switch
        {
            >= 60 => ((minutes / 60).ToString("0.#"), "小时"),
            > 0 and < 1 => (Math.Max(1, Math.Round(minutes * 60)).ToString("0"), "秒"),
            _ => (minutes.ToString("0.#"), "分钟")
        };
    }

    private static void LabelAt(Grid grid, string label, int column, int span, HorizontalAlignment alignment)
    {
        var text = new TextBlock { Text = label, FontSize = 12, HorizontalAlignment = alignment };
        text.SetResourceReference(ForegroundProperty, "MutedBrush");
        Grid.SetColumn(text, column);
        Grid.SetColumnSpan(text, span);
        grid.Children.Add(text);
    }

    private static void Describe(Border target, string details, TextBlock caption)
    {
        AutomationProperties.SetName(target, details);
        target.ToolTip = details;
        target.Focusable = true;
        string summary = caption.Text;
        target.MouseEnter += (_, _) => caption.Text = details;
        target.MouseLeave += (_, _) => caption.Text = summary;
        target.GotKeyboardFocus += (_, _) => { caption.Text = details; target.BringIntoView(); };
        target.LostKeyboardFocus += (_, _) => caption.Text = summary;
        target.MouseLeftButtonDown += (_, _) => target.Focus();
    }

    private void DrawTrend(DictationStats data)
    {
        int days = Period;
        var total = data.Total(days);
        Characters.Text = total.Characters.ToString("N0");
        TimeValue(Duration, DurationUnit, total.Milliseconds / 60000d);
        Speed.Text = total.PerMinute.ToString("N0");
        TimeValue(Saved, SavedUnit, total.SavedMinutes);
        Empty.Visibility = total.Sessions == 0 && Message.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        bool time = ByTime.IsChecked == true, countSessions = ByCount.IsChecked == true;
        string unit = time ? "分钟" : countSessions ? "次" : "字";
        string metric = time ? "时长" : countSessions ? "次数" : "字数";
        double Value(DictationDay day) => time ? day.Milliseconds / 60000d : countSessions ? day.Sessions : day.Characters;
        string Format(double value) => time && value is > 0 and < .1 ? $"{Math.Max(1, value * 60):0} 秒"
            : value.ToString(time || countSessions ? "#,0.#" : "N0") + " " + unit;
        TrendTitle.Text = (days == 90 ? "每 3 天" : "每日") + metric;
        TrendDetail.Text = $"共 {total.Sessions:N0} 次  ·  日均 {Format(Value(total) / days)}";
        int stride = days == 90 ? 3 : 1;
        int count = days / stride;
        var start = data.Today.AddDays(1 - days);
        var buckets = new DictationDay[count];
        for (int i = 0; i < days; i++) buckets[i / stride] += data[start.AddDays(i)];
        double peak = Math.Max(time ? 1 : 2, buckets.Max(Value));
        double step = Math.Pow(10, Math.Floor(Math.Log10(peak))) / 2;
        double scale = Math.Ceiling(peak / step) * step;
        Maximum.Text = scale.ToString("#,0.#") + " " + unit;
        Middle.Text = (scale / 2).ToString("#,0.##");
        Bars.Children.Clear();
        Labels.Children.Clear();
        Labels.ColumnDefinitions.Clear();
        for (int i = 0; i < count; i++)
        {
            var day = start.AddDays(i * stride);
            var bucket = buckets[i];
            bool latest = i == count - 1;
            var shape = new Border
            {
                Height = Value(bucket) == 0 ? 0 : Math.Max(3, 130 * Value(bucket) / scale),
                VerticalAlignment = VerticalAlignment.Bottom, MaxWidth = 36,
                CornerRadius = new CornerRadius(4, 4, 1, 1),
                Margin = new Thickness(3, 0, 3, 0),
                Opacity = latest ? 1 : 0.68
            };
            shape.SetResourceReference(BackgroundProperty, "StatsAccent");
            var hit = new Border { Background = Brushes.Transparent, Child = shape };
            string date = stride == 1 ? $"{day:M月d日}" : $"{day:M.d} – {day.AddDays(stride - 1):M.d}";
            Describe(hit, $"{date}    {Format(Value(bucket))}", TrendDetail);
            hit.MouseEnter += (_, _) => shape.Opacity = 1;
            hit.MouseLeave += (_, _) => shape.Opacity = latest ? 1 : 0.68;
            Bars.Children.Add(hit);
            Labels.ColumnDefinitions.Add(new ColumnDefinition());
            if (count == 7 || i % 5 == 0 || i == count - 1)
            {
                int span = count == 7 ? 1 : 3;
                bool first = i == 0 && span > 1, last = i == count - 1 && span > 1;
                LabelAt(Labels, i == count - 1 && stride == 1 ? "今天" : day.ToString("M.d"),
                    first ? 0 : last ? count - span : i - span / 2, span,
                    first ? HorizontalAlignment.Left : last ? HorizontalAlignment.Right : HorizontalAlignment.Center);
            }
        }
    }

    private static Border Tile(int level)
    {
        var square = new Border { Margin = new Thickness(1), CornerRadius = new CornerRadius(2),
            Opacity = level == 0 ? 1 : level * 0.25 };
        square.SetResourceReference(BackgroundProperty, level == 0 ? "WellBrush" : "StatsAccent");
        return square;
    }

    private void DrawCalendar(DictationStats data)
    {
        var (active, current, longest) = data.Activity();
        ActivityDetail.Text = $"近一年活跃 {active} 天";
        Streaks.Text = $"连续听写 {current} 天     最长连续 {longest} 天";
        Calendar.Children.Clear();
        Legend.Children.Clear();
        Months.Children.Clear();
        Months.ColumnDefinitions.Clear();
        for (int i = 0; i < 5; i++) Legend.Children.Add(Tile(i));
        var first = data.Today.AddDays(-364);
        var monday = first.AddDays(-((int)first.DayOfWeek + 6) % 7);
        for (int w = 0; w < 53; w++)
        {
            Months.ColumnDefinitions.Add(new ColumnDefinition());
            var day = monday.AddDays(w * 7);
            if (day.Day <= 7 && w <= 50) LabelAt(Months, day.ToString("M月"), w, Math.Min(4, 53 - w), HorizontalAlignment.Left);
        }
        for (int row = 0; row < 7; row++)
        for (int week = 0; week < 53; week++)
        {
            var day = monday.AddDays(week * 7 + row);
            if (day < first || day > data.Today) { Calendar.Children.Add(new Border()); continue; }
            var bucket = data[day];
            int level = bucket.Characters switch { 0 => 0, < 100 => 1, < 500 => 2, < 1500 => 3, _ => 4 };
            var cell = new Border { Background = Brushes.Transparent, Child = Tile(level) };
            Describe(cell, $"{day:yyyy年M月d日}    {bucket.Characters:N0} 字  ·  {bucket.Sessions} 次", ActivityDetail);
            Calendar.Children.Add(cell);
        }
    }
}
