using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Keyless.Core;
using Microsoft.Win32;

namespace Keyless.App;

public partial class CloudWindow
{
    private TeachingSession? _localCoach;
    private PersonalNote? _editingNote;

    internal void OpenLexiconFromEdit(string before, string after)
    {
        SelectPage("Lexicon", "Book");
        if (before.Length > 0 && before != after)
        {
            var observed = _v2Lexicon.ObserveExternalEdit(
                Guid.NewGuid(), before, before, after, "Keyless", null, DateTimeOffset.UtcNow);
            if (observed)
            {
                RefreshLexiconList();
                SyncV2EnginePrefs();
                Notify("已从本次修改自动提炼词条");
                return;
            }
        }
        Library.WrittenInput.Focus();
    }

    internal void SetLexiconSub(string sub)
    {
        Library.LibraryTitle.Text = "词典";
        if (_activePage == "Lexicon" && !InSettings) LocationLabel.Text = "词典";
        Library.LexBookView.Visibility = Visibility.Visible;
        Library.MemoryEditBar.Visibility = Visibility.Collapsed;
        SyncNavRadios();
        RefreshLexiconList();
    }

    private void SyncLexiconStyleChips()
    {
        if (LexiconPane.Child == null) return;
        Library.PeriodCycleBtn.Content = _prefs.OmitDictationPeriod ? "全部去句号"
            : _prefs.OmitChatPeriod ? "聊天去句号" : "保留句号";
        Library.SpaceToggleBtn.Content = _prefs.CompactMixedText ? "紧凑间距" : "标准间距";
    }

    private void CyclePeriodClick(object sender, RoutedEventArgs e)
    {
        if (Busy) return;
        Preferences next = (_prefs.OmitDictationPeriod, _prefs.OmitChatPeriod) switch
        {
            (false, false) => _prefs with { OmitChatPeriod = true, OmitDictationPeriod = false },
            (false, true) => _prefs with { OmitChatPeriod = false, OmitDictationPeriod = true },
            _ => _prefs with { OmitChatPeriod = false, OmitDictationPeriod = false }
        };
        Notify(SavePreferences(next) ?? "");
    }

    private void ToggleSpacingClick(object sender, RoutedEventArgs e)
    {
        if (Busy) return;
        Notify(SavePreferences(_prefs with { CompactMixedText = !_prefs.CompactMixedText }) ?? "");
    }

    private void UndoMemoryClick(object sender, RoutedEventArgs e)
    {
        if (Busy) return;
        if (V2UndoLastRemember())
        {
            RefreshLexiconList();
            return;
        }
        if (_ai != null && _ai.Memory.Undo())
        {
            RefreshLexiconList();
            Notify("已撤销上一次记忆修改");
            return;
        }
        if (_localCoach != null)
        {
            string res = _localCoach.Undo();
            RefreshLexiconList();
            Notify(res);
            return;
        }
        Notify("暂无可撤销的修改");
    }

    private void ToggleBackupBarClick(object sender, RoutedEventArgs e)
    {
        if (_ai == null) { RequirePlan(); return; }
        Library.BackupBar.Visibility = Library.BackupBar.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
        if (Library.BackupBar.Visibility == Visibility.Visible) Library.BackupPassword.Focus();
        else Library.BackupPassword.Clear();
    }

    private void BackupPwdChanged(object sender, RoutedEventArgs e) =>
        Library.BackupPwdHint.Visibility = Library.BackupPassword.Password.Length == 0 ? Visibility.Visible : Visibility.Collapsed;

    private void ExportBackupClick(object sender, RoutedEventArgs e) => TransferBackup(true);
    private void ImportBackupClick(object sender, RoutedEventArgs e) => TransferBackup(false);

    private void TransferBackup(bool export)
    {
        if (_ai == null) { RequirePlan(); return; }
        string secret = Library.BackupPassword.Password;
        if (secret.Length < 10) { Notify("备份密码至少 10 位"); return; }
        const string filter = "Keyless 加密记忆|*.klm";
        try
        {
            if (export)
            {
                var save = new SaveFileDialog { Filter = filter, FileName = "Keyless.klm" };
                if (save.ShowDialog(this) != true) return;
                File.WriteAllBytes(save.FileName, MemoryTransfer.Export(_ai.Memory.Notes, secret));
                Notify("加密备份已保存");
            }
            else
            {
                var open = new OpenFileDialog { Filter = filter };
                if (open.ShowDialog(this) != true) return;
                if (new FileInfo(open.FileName).Length > 2_000_000) throw new InvalidDataException();
                var notes = MemoryTransfer.Import(File.ReadAllBytes(open.FileName), secret);
                _ai.Memory.Replace(notes);
                RefreshLexiconList();
                Notify($"已还原 {notes.Length} 条记忆（可点撤销回退）");
            }
        }
        catch { Notify("请检查密码、文件格式与读写权限"); }
        finally { Library.BackupPassword.Clear(); Library.BackupBar.Visibility = Visibility.Collapsed; }
    }

    private void QuickWordTextChanged(object sender, TextChangedEventArgs e)
    {
        Library.HeardHint.Visibility = Library.HeardInput.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        Library.WrittenHint.Visibility = Library.WrittenInput.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void QuickWordKey(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        e.Handled = true;
        if (sender == Library.HeardInput && Library.WrittenInput.Text.Length == 0) Library.WrittenInput.Focus();
        else AddWordInline();
    }

    private void AddWordClick(object sender, RoutedEventArgs e) => AddWordInline();

    private void AddWordInline()
    {
        string written = Library.WrittenInput.Text.Trim();
        string heard = Library.HeardInput.Text.Trim();
        if (written.Length == 0) { Library.WrittenInput.Focus(); return; }
        if (heard.Length == 0) heard = written;
        var candidate = new WordRule(heard, written);
        try
        {
            var nextWords = _prefs.Words.Where(w => !w.Heard.Equals(heard, StringComparison.OrdinalIgnoreCase)).Append(candidate).ToArray();
            _ = new Writing(nextWords);
            if (SavePreferences(_prefs.WithWords(nextWords)) is { } err) { Notify(err); return; }
            if (string.Equals(heard, written, StringComparison.OrdinalIgnoreCase))
                _v2Lexicon.AddManual(written, Keyless.Core.V2.TermScope.Global, "", localOnly: false);
            else
                _v2Lexicon.AddManualRelation(heard, written, alwaysReplace: true, Keyless.Core.V2.TermScope.Global, "", localOnly: false);
            _localCoach = new TeachingSession(_prefs, SavePreferences);
            Library.BookQuery.Clear();
            Library.AllWords.IsChecked = true;
            Library.HeardInput.Clear();
            Library.WrittenInput.Clear();
            RefreshLexiconList();
            SyncV2EnginePrefs();
            RefreshPool();
            Notify($"已添加「{written}」");
        }
        catch (ArgumentException ex) { Notify(ex.Message); }
    }

    // Preferences and UnifiedLexicon stay synchronized on every hotword toggle.
    private void ToggleHotword(string written)
    {
        if (Busy) return;
        string key = Keyless.Core.V2.UnifiedLexicon.NormalizeKey(written);
        var v2Snap = _v2Lexicon.Snapshot();
        bool v2Cloud = v2Snap.Terms.Any(t => t.NormalizedKey == key && t.Status == Keyless.Core.V2.EntryStatus.Active && !t.LocalOnly);
        bool currently = v2Cloud || _prefs.SharedNames.Contains(written, StringComparer.OrdinalIgnoreCase);
        string[] next = currently
            ? _prefs.SharedNames.Where(n => !n.Equals(written, StringComparison.OrdinalIgnoreCase)).ToArray()
            : [.. _prefs.SharedNames, written];
        _v2Lexicon.SetTermLocalOnly(written, localOnly: currently);
        if (SavePreferences(_prefs with { SharedNames = next }) is { } err) { Notify(err); return; }
        RefreshLexiconList();
        SyncV2EnginePrefs();
        Notify(currently ? $"已取消热词「{written}」" : $"已将「{written}」设为热词");
    }

    private void SaveMemoryEditClick(object sender, RoutedEventArgs e)
    {
        if (_editingNote == null || _ai == null) return;
        var updated = _editingNote with { Name = Library.EditMemName.Text.Trim(), Value = Library.EditMemVal.Text.Trim() };
        if (_ai.Memory.Notes.Any(n => n != _editingNote && n.SameKey(updated))) { Notify("已有同名记忆"); return; }
        try
        {
            _ai.Memory.Remember([updated], _editingNote);
            Library.MemoryEditBar.Visibility = Visibility.Collapsed;
            _editingNote = null;
            RefreshLexiconList();
            Notify("记忆已更新");
        }
        catch { Notify("内容无效或超出长度限制"); }
    }

    private void CancelMemoryEditClick(object sender, RoutedEventArgs e)
    {
        _editingNote = null;
        Library.MemoryEditBar.Visibility = Visibility.Collapsed;
    }
}
