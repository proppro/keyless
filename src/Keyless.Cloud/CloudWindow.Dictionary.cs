using System.Windows;
using System.Windows.Controls;
using Keyless.Core;

namespace Keyless.App;

public partial class CloudWindow
{
    // Keep lightweight data, not a visual tree or a closure per dictionary entry.
    private sealed record BookEntry(string Source, string Content, WordRule? Word = null,
        PersonalNote? Note = null, string? Learned = null, string? Detail = null, bool Hot = false,
        Guid? V2TermId = null, string? V2Written = null)
    {
        public bool CanAct { get; } = Note != null || (Word != null && QwenRealtime.ValidName(Word.Written))
            || (V2TermId.HasValue && V2Written != null && QwenRealtime.ValidName(V2Written));
        public string ActionLabel => Note != null ? "编辑" : Hot ? "已设热词" : "设为热词";
        public string ActionName => $"{ActionLabel} {Content}";
        public string DeleteName => $"删除 {Content}";
        private int Split { get; } = Note == null ? Content.IndexOf(" → ", StringComparison.Ordinal) : -1;
        public string Prefix => Split > 0 ? Content[..Split] : "";
        public string Arrow => Split > 0 ? "   →   " : "";
        public string Value => Split > 0 ? Content[(Split + 3)..] : Content;
        public FontWeight Weight => Split > 0 ? FontWeights.SemiBold : FontWeights.Normal;
    }

    private (WordRule[] Words, string[] Shared, PersonalNote[] Notes, VocabularyEntry[] Learned, int V2Version)? _renderedBook;
    private BookEntry[] _entries = [];

    private void RefreshLexiconList()
    {
        if (LexiconPane.Child == null) return;
        SyncLexiconStyleChips();
        var words = _prefs.Words;
        var notes = _ai?.Memory.Notes ?? [];
        var v2Snap = _v2Lexicon.Snapshot();
        var current = (words, _prefs.SharedNames, notes, _vocabulary.Entries, v2Snap.Version);
        if (_renderedBook == current) return;

        // Forget rows (including the inactive account's private notes) even when hidden.
        if (_activePage != "Lexicon" || Library.LexBookView.Visibility != Visibility.Visible)
        {
            _entries = [];
            _renderedBook = null;
            Library.LexiconList.Replace(null);
            Library.NoWords.Visibility = Visibility.Collapsed;
            return;
        }

        _renderedBook = current;
        var entries = new List<BookEntry>(words.Length + notes.Length + v2Snap.Terms.Length);
        foreach (var group in _vocabulary.Groups())
            entries.Add(new(group.Label, group.Title, Learned: group.Items[0].Written, Detail: group.Detail));

        var hot = _prefs.SharedNames.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var v2LocalOnlyKeys = v2Snap.Terms
            .Where(t => t.Status == Keyless.Core.V2.EntryStatus.Active && t.LocalOnly)
            .Select(t => t.NormalizedKey)
            .ToHashSet(StringComparer.Ordinal);
        var v2CloudKeys = v2Snap.Terms
            .Where(t => t.Status == Keyless.Core.V2.EntryStatus.Active && !t.LocalOnly)
            .Select(t => t.NormalizedKey)
            .ToHashSet(StringComparer.Ordinal);

        var shownWritten = new HashSet<string>(StringComparer.Ordinal);
        for (int i = words.Length - 1; i >= 0; i--)
        {
            var word = words[i];
            string key = Keyless.Core.V2.UnifiedLexicon.NormalizeKey(word.Written);
            shownWritten.Add(key);
            string text = word.Heard == word.Written ? word.Written : $"{word.Heard} → {word.Written}";
            bool isHot = v2CloudKeys.Contains(key) || (hot.Contains(word.Written) && !v2LocalOnlyKeys.Contains(key));
            entries.Add(new("词典", text, Word: word, Hot: isHot));
        }

        // Also render V2 unified terms added via floating pill, QuickRememberMenu, or auto-learning
        foreach (var term in v2Snap.Terms
            .Where(t => t.Status is Keyless.Core.V2.EntryStatus.Active or Keyless.Core.V2.EntryStatus.Paused)
            .OrderByDescending(t => t.Pinned)
            .ThenByDescending(t => t.LastConfirmedUtc))
        {
            if (shownWritten.Contains(term.NormalizedKey)) continue;
            shownWritten.Add(term.NormalizedKey);
            var rel = v2Snap.Relations.FirstOrDefault(r => r.TermId == term.TermId && r.Status == Keyless.Core.V2.EntryStatus.Active);
            string content = rel != null ? $"{rel.Heard} → {term.Written}" : term.Written;
            string sourceLabel = term.Source switch
            {
                Keyless.Core.V2.TermSource.Auto => "自动",
                Keyless.Core.V2.TermSource.Remembered => "记住",
                _ => "词典"
            };
            string scopeDetail = term.Scope == Keyless.Core.V2.TermScope.Global ? "所有应用"
                : string.IsNullOrWhiteSpace(term.ScopeKey) ? "当前应用" : $"仅 {term.ScopeKey}";
            if (term.Status == Keyless.Core.V2.EntryStatus.Paused) scopeDetail += " · 已暂停";
            entries.Add(new(sourceLabel, content, Detail: scopeDetail, Hot: !term.LocalOnly, V2TermId: term.TermId, V2Written: term.Written));
        }

        foreach (var note in notes)
            entries.Add(new(note.Label, note.Description, Note: note));
        _entries = entries.ToArray();
        ApplyBookFilter(sameBook: false);
    }

    private void FilterBook(object sender, RoutedEventArgs e)
    {
        if (Library.LexiconList == null) return;
        ApplyBookFilter();
    }

    private void ApplyBookFilter(bool sameBook = true)
    {
        string query = Library.BookQuery.Text.Trim();
        Library.BookHint.Visibility = query.Length > 0 ? Visibility.Collapsed : Visibility.Visible;
        bool hot = Library.HotOnly.IsChecked == true, notes = Library.NotesOnly.IsChecked == true;
        var matches = !hot && !notes && query.Length == 0 ? _entries : _entries.Where(row =>
            (!hot || row.Hot) && (!notes || row.Note != null) &&
            row.Content.Contains(query, StringComparison.OrdinalIgnoreCase)).ToArray();
        Library.LexiconList.Replace(matches, sameBook);
        Library.NoWords.Text = _entries.Length == 0 ? "添加一组误听词和标准写法，下次听写时自动替换。" : "没有匹配的词条";
        Library.NoWords.Visibility = matches.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void EntryClick(object sender, RoutedEventArgs e)
    {
        if (e.OriginalSource is not Button button) return;
        if (button.Tag is "BookAction") BookAction(button, e);
        else if (button.Tag is "DeleteEntry") DeleteEntry(button, e);
    }

    private void BookAction(object sender, RoutedEventArgs e)
    {
        if (Busy || sender is not Button { DataContext: BookEntry entry }) return;
        if (entry.Note is { } note)
        {
            _editingNote = note;
            Library.EditMemName.Text = note.Name;
            Library.EditMemVal.Text = note.Value;
            Library.MemoryEditBar.Visibility = Visibility.Visible;
            Library.EditMemVal.Focus();
        }
        else if (entry.Word != null && entry.CanAct) ToggleHotword(entry.Word.Written);
        else if (entry.V2TermId.HasValue && entry.V2Written != null && entry.CanAct) ToggleHotword(entry.V2Written);
    }

    private void DeleteEntry(object sender, RoutedEventArgs e)
    {
        if (Busy || sender is not Button { DataContext: BookEntry entry }) return;
        if (entry.Learned != null)
        {
            _watch?.Cancel();
            SaveVocabulary(_vocabulary with { Entries = _vocabulary.Entries.Where(x => x.Written != entry.Learned).ToArray() });
            return;
        }
        if (entry.Word is { } word)
        {
            var next = _prefs.Words.Where(w => w != word).ToArray();
            var nextShared = _prefs.SharedNames.Where(n => !n.Equals(word.Written, StringComparison.OrdinalIgnoreCase)).ToArray();
            _v2Lexicon.DeleteByWordRule(word.Heard, word.Written);
            Notify(SavePreferences(_prefs.WithWords(next) with { SharedNames = nextShared }) ?? "已删除词条");
            _localCoach = new TeachingSession(_prefs, SavePreferences);
            RefreshLexiconList();
            SyncV2EnginePrefs();
            RefreshPool();
            return;
        }
        if (entry.V2TermId is { } v2Id)
        {
            V2DeleteTerm(v2Id);
            RefreshLexiconList();
            RefreshPool();
            Notify("已删除词条");
            return;
        }
        if (entry.Note is { } note && _ai != null)
        {
            try
            {
                _ai.Memory.Remember([], note);
                RefreshLexiconList();
                Notify("已删除，可撤销");
            }
            catch (Exception ex) when (ConnectionStore.StorageError(ex)) { Notify("删除失败"); }
        }
    }
}
