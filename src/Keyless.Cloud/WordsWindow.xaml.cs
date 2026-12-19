using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Keyless.Core;

namespace Keyless.App;

public partial class WordsWindow : Window
{
    private readonly Func<WordRule[], string?> _apply;
    private readonly ObservableCollection<WordRule> _words;
    private WordRule? _editing;

    internal WordsWindow(WordRule[] words, Func<WordRule[], string?> apply)
    {
        InitializeComponent();
        _apply = apply;
        _words = new(words);
        WordList.ItemsSource = _words;
        RefreshList();
        Loaded += (_, _) => HeardBox.Focus();
    }

    private void ShowError(string text)
    {
        ErrorText.Text = text;
        ErrorText.Visibility = text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    private void RefreshList()
    {
        EmptyWords.Visibility = _words.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        Footnote.Text = $"共 {_words.Count} 个词条";
        AddButton.Content = _editing is null ? "添加" : "更新";
    }

    private bool CommitEntry()
    {
        var candidate = new WordRule(HeardBox.Text.Trim(), WrittenBox.Text.Trim());
        try
        {
            _ = new Writing(_words.Where(item => item != _editing).Append(candidate));
            if (_editing != null) _words.Remove(_editing);
            _words.Add(candidate);
            ResetFields();
            WordList.ScrollIntoView(candidate);
            return true;
        }
        catch (ArgumentException ex)
        {
            ShowError(ex.Message);
            return false;
        }
    }

    private void ResetFields()
    {
        HeardBox.Clear();
        WrittenBox.Clear();
        _editing = null;
        ShowError("");
        RefreshList();
        HeardBox.Focus();
    }

    private void WordKey(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        e.Handled = true;
        if (sender == HeardBox && WrittenBox.Text.Length == 0) WrittenBox.Focus();
        else CommitEntry();
    }

    private void AddWord(object sender, RoutedEventArgs e) => CommitEntry();

    private void EditWord(object sender, RoutedEventArgs e)
    {
        var item = (WordRule)((Button)sender).DataContext;
        if (_editing == item) { ResetFields(); return; }
        if (_editing != null || HeardBox.Text.Length > 0 || WrittenBox.Text.Length > 0)
        {
            ShowError("请先添加或更新上方的词条，再编辑其他词条。");
            return;
        }
        _editing = item;
        HeardBox.Text = item.Heard;
        WrittenBox.Text = item.Written;
        RefreshList();
        WrittenBox.Focus();
        WrittenBox.SelectAll();
    }

    private void RemoveWord(object sender, RoutedEventArgs e)
    {
        var item = (WordRule)((Button)sender).DataContext;
        _words.Remove(item);
        if (_editing == item) ResetFields();
        else RefreshList();
    }

    private void Save(object sender, RoutedEventArgs e)
    {
        if ((_editing != null || HeardBox.Text.Length > 0 || WrittenBox.Text.Length > 0)
            && !CommitEntry()) return;
        if (_apply([.. _words]) is { } error) ShowError(error);
        else DialogResult = true;
    }
}
