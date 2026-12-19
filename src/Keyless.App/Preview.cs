using System.Windows;
using Keyless.App.Native;
using Keyless.Core;

namespace Keyless.App;

public partial class MainWindow
{
    private readonly System.Windows.Threading.DispatcherTimer _suggest = new() { Interval = TimeSpan.FromMilliseconds(300) };
    private WritingStyle _resultStyle;
    private Scene _scene;
    private ReviewReason _reviewReason;
    private string _baseline = "";
    private (int Start, int Length)? _selected;
    private Preferences? _undoLearning;
    private InputTarget.CorrectionSource? _source;
    private bool _reviewing, _readingSelection;

    private void TrackSelection(object sender, RoutedEventArgs e)
    {
        if (!_rendering && _hasResult && Editor.Text == _baseline)
            _selected = Editor.SelectionLength > 0 ? (Editor.SelectionStart, Editor.SelectionLength) : null;
    }

    private Learning? Candidate(string after) =>
        _reviewReason != ReviewReason.None ? null : Learning.Propose(_prefs, DraftSource, _resultStyle, _scene, _baseline, after, _selected);

    private TermHint? CurrentHint() => _hasResult && !_edited && _reviewReason == ReviewReason.None &&
        Editor.Text == _baseline ? TermHint.Suggest(_baseline, _prefs, _resultStyle) : null;

    private void RefreshSpellingHint()
    {
        var hint = CurrentHint();
        SpellingHint.Content = hint == null ? "" : $"仅改本次预览 · {hint.Heard} → {hint.Written}";
        SpellingHint.Visibility = hint == null ? Visibility.Collapsed : Visibility.Visible;
    }

    private void UseSpellingHint(object sender, RoutedEventArgs e)
    {
        if (CurrentHint() is not { } hint) return;
        Editor.SelectAll();
        Editor.SelectedText = hint.Preview;
        Editor.CaretIndex = Editor.Text.Length;
        _suggest.Stop();
        ResultNote.Text = "已修改预览 · 可复制";
        Editor.Focus();
    }

    private void OfferWord()
    {
        var label = _undoLearning != null ? "已记住，下次生效   ·   撤销" : Candidate(Editor.Text)?.Label ?? "";
        LearnLabel.Text = label;
        Learn.ToolTip = label;
        Learn.Visibility = label.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void LearnWord(object sender, RoutedEventArgs e)
    {
        var next = _undoLearning is { } prior
            ? (_prefs with { Words = prior.Words }).WithEnding(_scene, prior.Ending(_scene))
            : Candidate(Editor.Text)?.Next;
        if (next == null) return;
        var previous = _prefs;
        if (Apply(next) is { } error) { Notify(error); return; }
        _undoLearning = _undoLearning == null ? previous : null;
        _baseline = _prefs.Compose(_writing, DraftSource, _resultStyle, _scene);
        _selected = null;
        Notify("");
        OfferWord();
    }

    private async void LearnSelection()
    {
        if (_closing || _session != null || _settings != null || _readingSelection || _reviewing || _loading) return;
        if (!_prefs.LearnSelection || _source == null || _edited)
        {
            _overlay.ShowNotice("请先听写，再选中改好的整句");
            return;
        }
        var source = _source;
        _readingSelection = true;
        string? text;
        try { text = await source.ReadSelectionAsync(); }
        finally { _readingSelection = false; }
        if (_closing || _session != null || _settings != null || _reviewing || source != _source || _edited) return;
        if (text == null || Candidate(text) == null)
        {
            _overlay.ShowNotice("未找到单处修订，点此在无键中修改", 3500);
            return;
        }
        Restore();
        Editor.Text = text;
        _suggest.Stop();
        OfferWord();
        Learn.Focus();
        ResultNote.Text = "按回车确认记住";
    }

    private void OpenResult()
    {
        Restore();
        if (_hasResult && _session == null && _settings == null && !_reviewing)
        {
            Editor.Focus();
            Editor.CaretIndex = Editor.Text.Length;
        }
    }

    private void Review(object sender, RoutedEventArgs e)
    {
        var dialog = new ReviewWindow(_transcript.Raw, Editor.Text, _online.Polish, _resultStyle) { Owner = this };
        _reviewing = true;
        try
        {
            if (dialog.ShowDialog() != true) return;
            Editor.Text = dialog.Draft.Text;
            _suggest.Stop();
            Learn.Visibility = Visibility.Collapsed;
            ResultNote.Text = "仅更改当前预览";
            Notify("");
        }
        finally { _reviewing = false; }
    }
}
