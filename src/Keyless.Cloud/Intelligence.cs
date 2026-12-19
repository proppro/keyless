using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using Keyless.Core;

namespace Keyless.App;

public partial class CloudWindow
{
    private readonly PersonalSpace _space;
    private PersonalAI? _ai;
    private CancellationTokenSource? _editing;
    private string _revert = "";
    private Scene _scene;
    internal PersonalAI? Assistant { get => _ai; set => _ai = value; }

    private void LoadAI()
    {
        _ai = null;
        try { _ai = _space.Open(); }
        catch (Exception) { Notify("订阅或个人记忆无法读取，保留千问听写。"); }
    }

    private void Dialog(Func<Window> create)
    {
        if (Busy) return;
        _modal = true;
        _control.Dispose();
        _overlay?.Dismiss();
        try
        {
            var dialog = create();
            dialog.Owner = this;
            dialog.ShowDialog();
        }
        catch (Exception) { Notify("无法打开，请检查本机配置。"); }
        finally { _modal = false; Arm(); }
    }

    private void OpenPlan(object sender, RoutedEventArgs e)
    {
        if (Busy) return;
        Dialog(() => new AccountWindow(_space.Plan));
        LoadAI();
    }

    private bool RequirePlan()
    {
        if (_ai == null) OpenPlan(this, new RoutedEventArgs());
        if (_ai != null) return true;
        Notify("请授权使用 ChatGPT 订阅。");
        return false;
    }

    private void OpenMemory(object sender, RoutedEventArgs e)
    {
        if (RequirePlan()) Dialog(() => new MemoryWindow(_ai!));
    }

    private void LearnClick(object sender, RoutedEventArgs e)
    {
        if (_ai == null) { Teach(sender, e); return; }
        string sample = _original == Editor.Text || _original.Length + Editor.Text.Length > 11000 ? "" :
            $"请从我改过的文字里找出可以复用的写法。\n原稿：{_original}\n我的修改：{Editor.Text}";
        Dialog(() => new MemoryWindow(_ai, sample));
    }

    private void ToggleCommand(object sender, RoutedEventArgs e)
    {
        if (!_prefs.VoiceCommands)
        {
            if (!RequirePlan()) return;
            if (MessageBox.Show(this, "选中文字，按右 Ctrl + 空格说出编辑要求。选中文字和指令会发给 ChatGPT，结果仅在 Keyless 预览。这个组合键可能与输入法冲突。", "启用语音指令？",
                MessageBoxButton.OKCancel, MessageBoxImage.Question, MessageBoxResult.Cancel) != MessageBoxResult.OK) return;
        }
        Notify(SavePreferences(_prefs with { VoiceCommands = !_prefs.VoiceCommands }) ?? "");
    }

    private void SetMode(object sender, RoutedEventArgs e)
    {
        var mode = Enum.Parse<DictationMode>((string)((MenuItem)sender).Tag);
        if (mode != DictationMode.Original && !RequirePlan()) return;
        Notify(SavePreferences(_prefs with { Mode = mode }) ?? "");
    }

    private void ArrangeClick(object sender, RoutedEventArgs e)
    {
        if (_editing != null) { _editing.Cancel(); return; }
        ArrangeButton.ContextMenu.PlacementTarget = ArrangeButton;
        ArrangeButton.ContextMenu.Placement = PlacementMode.Top;
        ArrangeButton.ContextMenu.IsOpen = true;
    }

    private void Revert(object sender, RoutedEventArgs e)
    {
        if (!Busy && _revert.Length != 0)
        {
            (Editor.Text, _revert) = (_revert, Editor.Text);
            _original = Editor.Text;
        }
    }

    private async void EditClick(object sender, RoutedEventArgs e)
    {
        if (Busy || !RequirePlan()) return;
        await EditAsync(Enum.Parse<EditTask>((string)((MenuItem)sender).Tag));
    }

    internal async Task EditAsync(EditTask task)
    {
        if (Busy || _ai == null) return;
        string before = Editor.Text;
        using var edit = _editing = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        _control.Dispose();
        Settings.IsEnabled = Clear.IsEnabled = Again.IsEnabled = Coach.IsEnabled = Copy.IsEnabled = false;
        Editor.IsReadOnly = true;
        ArrangeButton.Content = "取消";
        Notify("正在使用 ChatGPT 订阅…");
        try
        {
            var next = await _ai.EditAsync(before, _scene, task, edit.Token);
            edit.Token.ThrowIfCancellationRequested();
            if (_exiting || Editor.Text != before || string.IsNullOrWhiteSpace(next)) return;
            Display(next);
            _revert = before;
            Notify("已整理，请核对。可在「整理」还原。");
        }
        catch (Exception ex) { Notify(PlanException.Explain(ex)); }
        finally
        {
            _editing = null;
            Settings.IsEnabled = Clear.IsEnabled = Again.IsEnabled = Coach.IsEnabled = Copy.IsEnabled = true;
            Editor.IsReadOnly = false;
            ArrangeButton.Content = "整理";
            Arm();
        }
    }

    private void ToggleContinuous()
    {
        if (_run != null) { End(false); return; }
        _ = BeginAsync(false, continuous: true);
    }
}
