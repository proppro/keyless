using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using Keyless.Core;

namespace Keyless.App;

internal partial class PersonalView
{
    private DictationStats? _snapshot;
    private DateOnly _month, _today;
    internal event Action<DateOnly>? DayChosen;

    internal void ShowDate(DateOnly selected, DictationStats? stats)
    {
        var today = stats?.Today ?? DateOnly.FromDateTime(DateTime.Now);
        var month = selected.AddDays(1 - selected.Day);
        int offset = ((int)month.DayOfWeek + 6) % 7;
        if (_month != month || _today != today || !ReferenceEquals(_snapshot, stats))
        {
            _month = month;
            _today = today;
            _snapshot = stats;
            UpdateMonth(offset);
        }

        // Selecting another day within this month must not rebuild 42 cells,
        // invalidate keyboard focus, or re-attach any handlers.
        ((RadioButton)MonthGrid.Children[offset + selected.Day - 1]).IsChecked = true;
        var day = stats?[selected] ?? default;
        DayTitle.Text = (selected == today ? "今天" : selected.ToString("M 月 d 日")) + "的听写";
        DayWords.Text = stats == null ? "—" : $"{day.Characters:N0} 字";
        var time = TimeSpan.FromMilliseconds(day.Milliseconds);
        string duration = time.TotalMinutes < 1 ? $"{time.TotalSeconds:0} 秒" : $"{time.TotalMinutes:0.#} 分钟";
        DayDetails.Text = stats == null ? "统计暂不可用" : day.Sessions == 0 ? "当天没有记录" : $"{day.Sessions} 次  ·  {duration}";
    }

    private void UpdateMonth(int offset)
    {
        MonthTitle.Text = _month.ToString("yyyy 年 M 月");
        NextMonth.IsEnabled = _month.AddMonths(1) <= _today;
        PrevMonth.IsEnabled = _month > _today.AddDays(-364);
        if (MonthGrid.Children.Count == 0)
        {
            var style = (Style)FindResource("DateButton");
            for (int i = 0; i < 42; i++)
            {
                var cell = new RadioButton { Style = style };
                cell.Click += PickDay;
                MonthGrid.Children.Add(cell);
            }
        }
        for (int i = 0; i < MonthGrid.Children.Count; i++)
        {
            var date = _month.AddDays(i - offset);
            var cell = (RadioButton)MonthGrid.Children[i];
            cell.Visibility = date.Month == _month.Month ? Visibility.Visible : Visibility.Hidden;
            if (cell.Visibility != Visibility.Visible) continue;
            var day = _snapshot?[date] ?? default;
            cell.Tag = date;
            cell.Content = date.Day.ToString();
            cell.IsEnabled = date <= _today && date >= _today.AddDays(-364);
            if (day.Sessions > 0) cell.SetResourceReference(BackgroundProperty, "MeterBrush");
            else cell.Background = Brushes.Transparent;
            AutomationProperties.SetName(cell, $"{date:M月d日} {day.Characters:N0} 字");
        }
    }

    private void PickDay(object sender, RoutedEventArgs e)
    {
        if (sender is RadioButton { IsEnabled: true, Tag: DateOnly day }) DayChosen?.Invoke(day);
    }
}
