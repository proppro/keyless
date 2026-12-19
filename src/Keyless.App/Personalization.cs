using System.Security.Cryptography;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Keyless.Core;

namespace Keyless.App;

public partial class MainWindow
{
    private readonly LibraryStore _libraryStore;
    private PersonalLibrary _book = new();
    private bool _libraryLocked;
    private Button? _page;

    private static bool StorageError(Exception ex) => ex is CryptographicException or JsonException or
        UnauthorizedAccessException or IOException or InvalidDataException or ArgumentException;

    private void LoadPersonalData()
    {
        try { _book = _libraryStore.Load(); }
        catch (Exception ex) when (StorageError(ex))
        {
            _libraryLocked = true;
            Notify("无法读取当前用户的加密记录，已暂停记忆和历史。原文件未更改。");
        }
    }

    private bool CommitBook(PersonalLibrary next)
    {
        if (_libraryLocked) { Notify("加密记录不可用，未覆盖原文件。"); return false; }
        if (ReferenceEquals(_book, next)) return true;
        try
        {
            _libraryStore.Save(next);
            _book = next;
            return true;
        }
        catch (Exception ex) when (StorageError(ex))
        {
            Notify("无法写入本机加密记录。请检查账户权限和剩余磁盘空间。");
            return false;
        }
    }

    // Reading a history item or a saved example never delivers text or invokes a provider.
    private void OpenEntry(object sender, RoutedEventArgs e)
    {
        if (((Button)sender).DataContext is not LibraryRow row) return;
        ShowPage(HomeButton);
        _scene = row.Scene;
        _resultStyle = row.Style;
        _hasResult = true;
        _transcript = new(row.Source, row.Source);
        SetEditor(row.Text, row.Phrase != null ? ReviewReason.Memory : ReviewReason.None);
        ResultNote.Text = "已打开本地记录 · 仅预览";
        RenderIdle();
    }

    // Only use built-in terms on the home page. Never expose a personal word or phrase in a demo.
    private void DemoChanged(object sender, RoutedEventArgs e)
    {
        DemoRaw.Text = sender == DemoWork ? "王老师您好，嗯，想确认您周五是否方便线上沟通。"
            : sender == DemoCode ? "请用 codex 检查 github 上的 api 文档。"
            : "嗯，明天下午三点，不对，四点开会，大家提前看一下新设计。";
        RefreshDemo();
    }

    private static readonly Writing ExampleWriter = new([], true);
    private void RefreshDemo() =>
        DemoResult.Text = DictationPlan.Create(new Preferences(), ExampleWriter, DemoRaw.Text, _prefs.Style, Scene.General).Text;

    private void TryText(object sender, RoutedEventArgs e)
    {
        if (_reviewing || _session != null) return;
        _reviewing = true;
        try
        {
            var dialog = new PhraseWindow(_hasResult ? _transcript.Raw : DemoRaw.Text) { Owner = this };
            if (dialog.ShowDialog() != true || _closing) return;
            ShowLocalDraft(dialog.Original.Text.Trim());
        }
        finally { _reviewing = false; }
    }

    internal void ShowLocalDraft(string input)
    {
        _scene = Scene.General;
        _resultStyle = _prefs.Style;
        _hasResult = true;
        _transcript = new(input, input);
        var plan = ComposePreview(input, input, _scene, _resultStyle);
        SetEditor(plan.Text, plan.Review);
        ResultNote.Text = "文字试用 · 仅本机";
        Notify("");
        RenderIdle();
    }

    private DictationPlan ComposePreview(string draft, string raw, Scene scene, WritingStyle style)
    {
        var plan = DictationPlan.Create(_prefs, _writing, draft, style, scene);
        return _book.Recall(plan, raw, scene, style);
    }

    private void Remember(object sender, RoutedEventArgs e)
    {
        if (!_hasResult || _reviewing || _session != null || _libraryLocked) return;
        if (_transcript.Raw.Length > PersonalLibrary.PhraseLength || Editor.Text.Length > PersonalLibrary.PhraseLength
            || !TextDelivery.CanType(Editor.Text) || !TextDelivery.CanType(_transcript.Raw))
        {
            Notify("记忆仅支持最多 512 字的单行原话和修改稿。");
            return;
        }
        _reviewing = true;
        try
        {
            var dialog = new PhraseWindow(_book, _scene, _resultStyle, _transcript.Raw, Editor.Text) { Owner = this };
            if (dialog.ShowDialog() != true || _closing || dialog.Updated == null || !CommitBook(dialog.Updated)) return;
            SetEditor(dialog.Preferred.Text.Trim(), ReviewReason.Memory);
            ResultNote.Text = "已记住 · 仅修改预览";
            Notify(_book.Paused ? "写法已保存，记忆当前暂停。" : "已保存到个人记忆。相同场景、模式和原话下会显示建议。", false);
        }
        finally { _reviewing = false; }
    }

    private void ManagePhrase(object sender, RoutedEventArgs e)
    {
        if (_reviewing || _session != null || _libraryLocked || _page != MemoryButton) return;
        _reviewing = true;
        try
        {
            var dialog = ((Button)sender).DataContext is LibraryRow { Phrase: { } p }
                ? new PhraseWindow(_book, p.Scene, p.Style, p.Source, p.Preferred)
                : new PhraseWindow(_book, _prefs.Style);
            dialog.Owner = this;
            if (dialog.ShowDialog() != true || _closing || dialog.Updated == null) return;
            ChangeBook(dialog.Updated);
        }
        finally { _reviewing = false; }
    }

    private void Navigate(object sender, RoutedEventArgs e) => ShowPage((Button)sender);
    private void ShowDesk(object sender, RoutedEventArgs e) => ShowPage(HomeButton);

    private void ShowPage(Button page)
    {
        if (_session != null || _reviewing) return;
        if (_page != page) Notify("");
        _page = page;
        foreach (var item in new[] { HomeButton, HistoryButton, StylesButton, MemoryButton })
        {
            item.Background = item == page ? (Brush)FindResource("NavActive") : Brushes.Transparent;
            item.Foreground = (Brush)FindResource(item == page ? "Accent" : "Quiet");
            item.FontWeight = item == page ? FontWeights.SemiBold : FontWeights.Normal;
        }
        PageTitle.Text = page.Content.ToString();
        Desk.Visibility = page == HomeButton ? Visibility.Visible : Visibility.Collapsed;
        StylesPane.Visibility = page == StylesButton ? Visibility.Visible : Visibility.Collapsed;
        LibraryPane.Visibility = page == HistoryButton || page == MemoryButton ? Visibility.Visible : Visibility.Collapsed;
        Records.ItemsSource = null;
        if (page == StylesButton) LoadStyles();
        if (page == HistoryButton || page == MemoryButton) RenderLibrary();
    }

    private void LoadStyles()
    {
        SceneChat.IsChecked = _prefs.WeChatStyle;
        SceneDocument.IsChecked = _prefs.WordStyle;
        SceneEditor.IsChecked = _prefs.EditorStyle;
        foreach (var (control, scene) in new[] { (GeneralPeriod, Scene.General), (ChatPeriod, Scene.Chat),
            (DocumentPeriod, Scene.Document), (EditorPeriod, Scene.Editor) })
        {
            control.ItemsSource = new[] { "跟随模式", "保留句号", "省略句号" };
            control.SelectedIndex = (int)_prefs.Ending(scene);
        }
    }

    private void SaveStyles(object sender, RoutedEventArgs e)
    {
        var next = _prefs with
        {
            WeChatStyle = SceneChat.IsChecked == true, WordStyle = SceneDocument.IsChecked == true,
            EditorStyle = SceneEditor.IsChecked == true, GeneralEnd = (SentenceEnd)GeneralPeriod.SelectedIndex,
            ChatEnd = (SentenceEnd)ChatPeriod.SelectedIndex, DocumentEnd = (SentenceEnd)DocumentPeriod.SelectedIndex,
            EditorEnd = (SentenceEnd)EditorPeriod.SelectedIndex
        };
        if (Apply(next) is { } error) { Notify(error); return; }
        _undoLearning = null;
        Notify("写作风格已保存，下次听写生效。", false);
    }

    private sealed record LibraryRow(string Source, string Text, string Label, Scene Scene, WritingStyle Style,
        PersonalPhrase? Phrase, HistoryEntry? History);

    private void RenderLibrary()
    {
        var memory = _page == MemoryButton;
        var rows = memory
            ? _book.Phrases.Select(p => new LibraryRow(p.Source, p.Preferred, $"{p.Scope}   ·   {p.Created.LocalDateTime:g}",
                p.Scene, p.Style, p, null)).ToArray()
            : _book.History.Select(h => new LibraryRow(h.Source, h.Text, $"{h.Scope}   ·   {h.Created.LocalDateTime:g}",
                h.Scene, h.Style, null, h)).ToArray();
        Records.ItemsSource = rows;
        LibraryHint.Text = _libraryLocked ? "文件无法解密或已损坏，暂不写入。请用创建记录的 Windows 账户打开，或备份后移走 settings.personal.dat。" :
            memory ? "只记住你确认过的整句。原话、场景和模式都相同时会提示核对，改口和列表优先。整句记忆不参与自动在线整理。" :
            "默认不记录。开启后最多保留最近 50 条听写原文与成稿，单栏限 8000 字。只在本机用 Windows 账户加密，不保存音频。";
        RecordCount.Text = memory ? $"整句记忆  ·  {rows.Length} / {PersonalLibrary.PhraseLimit}" : $"听写记录  ·  {rows.Length}";
        LibrarySwitch.Content = memory ? _book.Paused ? "恢复记忆" : "暂停记忆" :
            _book.KeepHistory ? "关闭历史" : "开启历史";
        LibrarySwitch.IsEnabled = AddPhrase.IsEnabled = !_libraryLocked;
        ClearRecords.IsEnabled = ExportButton.IsEnabled = rows.Length > 0;
        AddPhrase.Visibility = ExportButton.Visibility = memory ? Visibility.Visible : Visibility.Collapsed;
        NoRecords.Visibility = rows.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        EmptyTitle.Text = memory ? "还没有记住的写法" : _book.KeepHistory ? "还没有历史记录" : "历史记录已关闭";
        EmptyHint.Text = memory ? "点「新增记忆」预设常用句，或修改听写结果后点「记住这句」。" :
            _book.KeepHistory ? "下次成功听写后会在这里显示。" : "开启后只保存之后的听写，关闭时清空历史。";
    }

    private bool Confirm(string message)
    {
        _reviewing = true;
        try { return MessageBox.Show(this, message, "无键 · 本地数据", MessageBoxButton.OKCancel,
            MessageBoxImage.Question, MessageBoxResult.Cancel) == MessageBoxResult.OK; }
        finally { _reviewing = false; }
    }

    private void ChangeBook(PersonalLibrary next)
    {
        if (!CommitBook(next)) return;
        Notify("");
        RenderLibrary();
    }

    private void ToggleLibrary(object sender, RoutedEventArgs e)
    {
        if (_page == MemoryButton) ChangeBook(_book with { Paused = !_book.Paused });
        else if (!_book.KeepHistory || Confirm("关闭并清空本机听写历史？已确认的整句记忆不会删除。"))
            ChangeBook(_book.WithHistory(!_book.KeepHistory));
    }

    private void RemoveEntry(object sender, RoutedEventArgs e)
    {
        if (((Button)sender).DataContext is not LibraryRow row || !Confirm("删除这条记录？此操作无法撤销。")) return;
        ChangeBook(row.Phrase != null ? _book with { Phrases = _book.Phrases.Where(p => p != row.Phrase).ToArray() }
            : _book with { History = _book.History.Where(h => h != row.History).ToArray() });
    }

    private void ClearEntries(object sender, RoutedEventArgs e)
    {
        bool memory = _page == MemoryButton;
        if (!Confirm(memory ? "删除所有整句记忆？个人词典和历史记录不受影响。" : "删除所有听写历史？已确认的整句记忆不会删除。")) return;
        ChangeBook(memory ? _book with { Phrases = [] } : _book with { History = [] });
    }

    private void ExportMemory(object sender, RoutedEventArgs e)
    {
        if (!Confirm("将已确认的原话和修改稿导出为未加密的 JSONL 文件？文件可能包含个人信息，不包含听写历史。")) return;
        _reviewing = true;
        try
        {
            var file = new Microsoft.Win32.SaveFileDialog { Filter = "JSON Lines|*.jsonl", FileName = "Keyless-examples.jsonl" };
            if (file.ShowDialog(this) != true) return;
            if (!string.Equals(Path.GetExtension(file.FileName), ".jsonl", StringComparison.OrdinalIgnoreCase))
            { Notify("请使用 .jsonl 扩展名。"); return; }
            File.WriteAllLines(file.FileName, _book.ExportExamples());
            Notify("已导出本机样本，请妥善保管。", false);
        }
        catch (Exception ex) when (StorageError(ex)) { Notify("写入失败，请检查导出目录。"); }
        finally { _reviewing = false; }
    }
}
