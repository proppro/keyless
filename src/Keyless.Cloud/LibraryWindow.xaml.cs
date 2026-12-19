using System.Windows;
using System.Windows.Controls;
using Keyless.Core;

namespace Keyless.App;

public partial class LibraryWindow : Window
{
    private PersonalLibrary _book;
    private readonly bool _history;
    private readonly Func<PersonalLibrary, bool> _save;
    private readonly WritingStyle _style;

    internal sealed record Entry(string Source, string Text, string Label, Scene Scene, WritingStyle Style,
        PersonalPhrase? Phrase, HistoryEntry? Record)
    {
        public Visibility CanEdit => Phrase == null ? Visibility.Collapsed : Visibility.Visible;
    }

    internal Entry? Opened { get; private set; }

    internal LibraryWindow(PersonalLibrary book, bool history, Func<PersonalLibrary, bool> save, WritingStyle style)
    {
        InitializeComponent();
        (_book, _history, _save, _style) = (book, history, save, style);
        Title = Heading.Text = history ? "听写历史" : "个人记忆";
        New.Visibility = Export.Visibility = history ? Visibility.Collapsed : Visibility.Visible;
        Refresh();
    }

    private void Refresh()
    {
        Records.ItemsSource = _history
            ? _book.History.Select(h => new Entry(h.Source, h.Text, h.Created.LocalDateTime.ToString("MM-dd  HH:mm"),
                h.Scene, h.Style, null, h)).ToArray()
            : _book.Phrases.Select(p => new Entry(p.Source, p.Preferred, p.Scope, p.Scene, p.Style, p, null)).ToArray();
        Toggle.Content = _history ? _book.KeepHistory ? "关闭历史" : "开启历史" : _book.Paused ? "恢复记忆" : "暂停记忆";
        Hint.Text = _history ? "本机加密保留最近 50 条文字，不存音频。" : "仅在原话、场景和模式匹配时建议写法。";
        Empty.Text = _history ? _book.KeepHistory ? "还没有听写记录" : "历史记录已关闭" : "还没有记住的写法";
        Empty.Visibility = Records.Items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        RemoveAll.IsEnabled = Export.IsEnabled = Records.Items.Count > 0;
    }

    private void Commit(PersonalLibrary next)
    {
        if (!_save(next)) { MessageBox.Show(this, "未能写入加密记录。", Title); return; }
        _book = next;
        Refresh();
    }
    private bool Confirm(string message) => MessageBox.Show(this, message, Title,
        MessageBoxButton.OKCancel, MessageBoxImage.Question, MessageBoxResult.Cancel) == MessageBoxResult.OK;

    private void Change(object sender, RoutedEventArgs e)
    {
        if (!_history) Commit(_book with { Paused = !_book.Paused });
        else if (!_book.KeepHistory || Confirm("关闭并清空本机历史？")) Commit(_book.WithHistory(!_book.KeepHistory));
    }
    private void Open(object sender, RoutedEventArgs e)
    {
        Opened = (Entry)((Button)sender).DataContext;
        DialogResult = true;
    }
    private void Modify(object sender, RoutedEventArgs e)
    {
        var dialog = ((Button)sender).DataContext is Entry { Phrase: { } p }
            ? new PhraseWindow(_book, p.Scene, p.Style, p.Source, p.Preferred) : new PhraseWindow(_book, _style);
        dialog.Owner = this;
        if (dialog.ShowDialog() == true && dialog.Updated != null) Commit(dialog.Updated);
    }
    private void Delete(object sender, RoutedEventArgs e)
    {
        if (!Confirm("删除这条记录？")) return;
        var item = (Entry)((Button)sender).DataContext;
        Commit(_history ? _book with { History = _book.History.Where(h => h != item.Record).ToArray() } :
            _book with { Phrases = _book.Phrases.Where(p => p != item.Phrase).ToArray() });
    }
    private void Clear(object sender, RoutedEventArgs e)
    {
        if (Confirm($"清空全部{Title}？此操作无法撤销。"))
            Commit(_history ? _book with { History = [] } : _book with { Phrases = [] });
    }
    private void SaveExamples(object sender, RoutedEventArgs e)
    {
        if (!Confirm("导出未加密的原话和写法？文件可能包含个人信息。")) return;
        try
        {
            var file = new Microsoft.Win32.SaveFileDialog { Filter = "JSON Lines|*.jsonl", FileName = "Keyless-examples.jsonl" };
            if (file.ShowDialog(this) != true || !System.IO.Path.GetExtension(file.FileName).Equals(".jsonl", StringComparison.OrdinalIgnoreCase)) return;
            File.WriteAllLines(file.FileName, _book.ExportExamples());
        }
        catch (Exception ex) when (ConnectionStore.StorageError(ex)) { MessageBox.Show(this, "写入失败，请检查导出目录。", Title); }
    }
}
