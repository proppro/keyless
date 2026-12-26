using System.Windows;
using Keyless.App.Native;
using Keyless.Core;

namespace Keyless.App;

public partial class CloudWindow
{
    private ProtectedStore<SharedVocabulary>? _vocabularyStore;
    private SharedVocabulary _vocabulary = SharedVocabulary.Empty;
    private CancellationTokenSource? _watch;

    private void LoadVocabulary()
    {
        _watch?.Cancel();
        _vocabularyStore = null;
        _vocabulary = SharedVocabulary.Empty;
        try
        {
            var store = _space.Vocabulary();
            var current = store.Read() ?? SharedVocabulary.Empty;
            if (current.Entries is not { Length: <= 500 } || current.Entries.Any(e =>
                e is not { Apps: not null, Projects: not null, Heard.Length: > 0, Written.Length: > 0 }))
                throw new InvalidDataException();
            _vocabulary = current;
            _vocabularyStore = store;
        }
        catch { Notify("自动词库不可读，已保留原文件并停用学习"); }
    }

    private void SaveVocabulary(SharedVocabulary next)
    {
        if (ReferenceEquals(next, _vocabulary) || _vocabularyStore == null) return;
        try
        {
            _vocabularyStore.Save(next);
            _vocabulary = next;
        }
        catch { Notify("未能保存自动词库，原有记录已保留"); }
        RefreshLexiconList();
    }

    private void ToggleLearning(object sender, RoutedEventArgs e)
    {
        if (Busy) { SyncLexiconStyleChips(); return; }
        _watch?.Cancel();
        bool enabled = Library.AutoLearn.IsChecked == true;
        SaveVocabulary(_vocabulary with { Enabled = enabled, ShareHotwords = enabled && Library.ShareLearned.IsChecked == true });
    }

    private async Task WatchInsertion(InputTarget.DictationWatch watch, AppContextInfo context, string inserted)
    {
        using var pending = _watch = new CancellationTokenSource();
        var before = _vocabulary;
        var notes = _ai?.Memory.Notes ?? [];
        try
        {
            await watch.WatchAsync(inserted, final =>
            {
                if (pending.IsCancellationRequested || _exiting || _watch != pending) return;
                // Evaluate the final edit against the pre-insertion snapshot. Intermediate
                // spellings and the initial occurrence must never count as extra votes.
                var next = before.Observe(context, inserted, final, DateTimeOffset.UtcNow, notes);
                if (!ReferenceEquals(next, before)) SaveVocabulary(next);
            }, pending.Token);
        }
        catch (Exception) { /* A disappearing or slow accessibility provider cannot affect delivery. */ }
        finally { if (_watch == pending) _watch = null; }
    }
}
