using System.Windows;
using Keyless.Core;

namespace Keyless.App;

public partial class MainWindow
{
    private readonly System.Windows.Threading.DispatcherTimer _suggest = new() { Interval = TimeSpan.FromMilliseconds(300) };
    private WritingStyle _resultStyle;
    private string _baseline = "";
    private WordRule? _lastLearned;
    private bool _reviewing;

    private WordRule? Candidate()
    {
        var pair = Revision.Suggest(_baseline, Editor.Text);
        if (pair is null || _resultStyle == WritingStyle.Verbatim) return null;
        // Only offer a rule that can reproduce this edit on the original transcript.
        if (_prefs.Words.Any(w => w.Heard.Trim().Equals(pair.Heard, StringComparison.OrdinalIgnoreCase)))
            return null;
        if (_prefs.Words.Length >= Writing.MaxRules) return null;
        var writer = new Writing([.. _prefs.Words, pair], _prefs.TechnicalTerms);
        if (writer.Format(_raw, _resultStyle) == Editor.Text) return pair;
        // The built-in spelling may have already normalized the heard term.
        var original = Revision.Suggest(_raw.Trim(), Editor.Text);
        if (original is null || original == pair ||
            _prefs.Words.Any(w => w.Heard.Trim().Equals(original.Heard, StringComparison.OrdinalIgnoreCase))) return null;
        writer = new Writing([.. _prefs.Words, original], _prefs.TechnicalTerms);
        return writer.Format(_raw, _resultStyle) == Editor.Text ? original : null;
    }

    private void OfferWord()
    {
        var label = _lastLearned != null ? $"已记住「{_lastLearned.Written}」   撤销" :
            Candidate() is { } pair ? $"记住   {pair.Heard} → {pair.Written}" : "";
        LearnLabel.Text = label;
        Learn.ToolTip = label;
        Learn.Visibility = label.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void LearnWord(object sender, RoutedEventArgs e)
    {
        var pair = _lastLearned ?? Candidate();
        if (pair is null) return;
        WordRule[] words = _lastLearned == null ? [.. _prefs.Words, pair] :
            _prefs.Words.Where(r => r != pair).ToArray();
        if (Apply(_prefs with { Words = words }) is { } error) { Notify(error); return; }
        _lastLearned = _lastLearned == null ? pair : null;
        Notify("");
        OfferWord();
    }

    private void Review(object sender, RoutedEventArgs e)
    {
        var dialog = new ReviewWindow(_raw, Editor.Text) { Owner = this };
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
