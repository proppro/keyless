using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Keyless.App.Audio;
using Keyless.App.Native;
using Keyless.Core;

namespace Keyless.App;

public partial class SettingsWindow : Window
{
    private Preferences _current;
    private readonly bool _wordsOnly;
    private readonly Func<Preferences, string?> _apply;
    private readonly ObservableCollection<WordRule> _words;
    private WordRule? _editing;

    internal SettingsWindow(Preferences current, bool wordsOnly, Func<Preferences, string?> apply)
    {
        InitializeComponent();
        _current = current;
        _wordsOnly = wordsOnly;
        _apply = apply;
        _words = new(current.Words);
        if (wordsOnly)
        {
            Transfer.Visibility = Visibility.Visible;
            ResetEndings.Visibility = Enum.GetValues<Scene>().Any(s => current.Ending(s) != SentenceEnd.Default)
                ? Visibility.Visible : Visibility.Collapsed;
            Title = TitleText.Text = "个人词典";
            Options.Visibility = Visibility.Collapsed;
            DictionaryPanel.Visibility = Visibility.Visible;
            WordList.ItemsSource = _words;
            RefreshList();
            Loaded += (_, _) => HeardBox.Focus();
            return;
        }

        SpeechCleanup.IsChecked = current.CleanSpeech;
        Precision.IsChecked = current.UsePrecision;
        if (Directory.Exists(Path.Combine(AppContext.BaseDirectory, "models", "precision")))
        {
            Precision.Visibility = Visibility.Visible;
            OptionsFootnote.Visibility = Visibility.Collapsed;
        }
        LearnOutside.IsChecked = current.LearnSelection;
        Terms.IsChecked = current.TechnicalTerms;
        if (Directory.Exists(Path.Combine(AppContext.BaseDirectory, "models", "funasr")))
        {
            Terms.Content = "优先识别个人词典、GitHub、Codex 等术语";
            ((System.Windows.Controls.ComboBoxItem)LanguageChoice.Items[1]).Content = "自动识别（中、英、日）";
        }
        Chat.IsChecked = current.WeChatStyle;
        Office.IsChecked = current.WordStyle;
        Code.IsChecked = current.EditorStyle;
        var devices = MicDevice.Available();
        KeysChoice.ItemsSource = ShortcutSpec.All;
        KeysChoice.SelectedItem = ShortcutSpec.Get(current.Shortcut);
        DeviceChoice.ItemsSource = devices;
        DeviceChoice.SelectedItem = devices.Find(d => d.Id == current.Device) ?? devices[0];
        TriggerChoice.SelectedIndex = (int)current.Trigger;
        LanguageChoice.SelectedIndex = (int)current.Language;
        DeliveryChoice.SelectedIndex = current.InsertAtCursor ? 0 : 1;
        if (((MicDevice)DeviceChoice.SelectedItem).Id != current.Device)
            ShowError("原麦克风未连接。保存后将使用当前选择。");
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
            // Recognition reads the newest eligible terms from the end.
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

    private void Import(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFileDialog { Filter = "无键词典|*.json" };
        if (dialog.ShowDialog(this) != true) return;
        try
        {
            if (new FileInfo(dialog.FileName).Length > 512 * 1024) throw new ArgumentException("词典文件过大。");
            var merged = Revision.Import(_words, File.ReadAllBytes(dialog.FileName));
            foreach (var item in merged.Skip(_words.Count)) _words.Add(item);
            ShowError("");
            RefreshList();
        }
        catch (ArgumentException ex) { ShowError(ex.Message); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            ShowError("无法导入，请检查词典文件。");
        }
    }

    private void Export(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.SaveFileDialog { Filter = "无键词典|*.json", FileName = "Keyless-Words.json" };
        if (dialog.ShowDialog(this) != true) return;
        try
        {
            File.WriteAllBytes(dialog.FileName, System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(_words));
            ShowError("");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { ShowError("无法写入词典文件。"); }
    }

    private void ForgetEndings(object sender, RoutedEventArgs e)
    {
        foreach (var scene in Enum.GetValues<Scene>()) _current = _current.WithEnding(scene, SentenceEnd.Default);
        ResetEndings.Content = "保存后重置";
        ResetEndings.IsEnabled = false;
    }

    private void Discard(object sender, RoutedEventArgs e) => DialogResult = false;

    private void Save(object sender, RoutedEventArgs e)
    {
        if (_wordsOnly && (_editing != null || HeardBox.Text.Length > 0 || WrittenBox.Text.Length > 0)
            && !CommitEntry()) return;
        var next = _wordsOnly ? _current with { Words = [.. _words] } : _current with
        {
            WeChatStyle = Chat.IsChecked == true,
            WordStyle = Office.IsChecked == true,
            EditorStyle = Code.IsChecked == true,
            CleanSpeech = SpeechCleanup.IsChecked == true,
            LearnSelection = LearnOutside.IsChecked == true,
            TechnicalTerms = Terms.IsChecked == true,
            Shortcut = ((ShortcutSpec)KeysChoice.SelectedItem).Value,
            Trigger = (ActivationMode)TriggerChoice.SelectedIndex,
            Device = ((MicDevice)DeviceChoice.SelectedItem).Id,
            Language = (SpeechLanguage)LanguageChoice.SelectedIndex,
            UsePrecision = Precision.IsChecked == true,
            InsertAtCursor = DeliveryChoice.SelectedIndex == 0
        };
        if (_apply(next) is { } error) ShowError(error);
        else DialogResult = true;
    }
}
