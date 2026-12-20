using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using Keyless.Core;

namespace Keyless.App;

public partial class CloudWindow
{
    private readonly PersonalSpace _space;
    private PersonalAI? _ai;
    private CancellationTokenSource? _editing;
    private CancellationTokenSource? _planBusy;
    private PlanAccount? _selectedPlanAccount;
    private string _revert = "";
    private Scene _scene;
    private long _modelPopupClosedOnToggleAt;

    internal PersonalAI? Assistant
    {
        get => _ai;
        set
        {
            _ai = value;
            SyncConnectionBadge();
            RefreshLexiconList();
        }
    }

    private void LoadAI()
    {
        _ai = null;
        try { _ai = _space.Open(); }
        catch (Exception) { Notify("订阅或个人记忆无法读取，保留千问听写。"); }
    }

    private void SyncPlanUI()
    {
        var plan = _space.Plan;
        var accounts = plan.Profiles.Accounts;
        var active = plan.Profiles.Active;
        if (_selectedPlanAccount == null || !accounts.Contains(_selectedPlanAccount))
            _selectedPlanAccount = active ?? accounts.FirstOrDefault();

        var current = _selectedPlanAccount;
        bool connected = current?.Allowed == true && current == active;

        PlanDot.Fill = (Brush)FindResource(connected ? "OkBrush" : "MutedBrush");
        PlanStateLabel.Foreground = (Brush)FindResource(connected ? "OkBrush" : "MutedBrush");
        PlanStateLabel.Text = connected
            ? (string.IsNullOrEmpty(current?.Email) ? "已连接" : current.Email)
            : current?.Access.Length > 0 ? "需重新授权" : "未连接";

        PlanLogoutBtn.Visibility = current?.Access.Length > 0 ? Visibility.Visible : Visibility.Collapsed;

        // Multi-account switcher pills (only if accounts exist)
        PlanAccountsPanel.Children.Clear();
        PlanAccountsPanel.Visibility = accounts.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        foreach (var acc in accounts)
        {
            PlanAccountsPanel.Children.Add(CreatePillButton(acc.Label, acc == current, () =>
            {
                _selectedPlanAccount = acc;
                SyncPlanUI();
            }));
        }
        if (accounts.Length > 0)
        {
            PlanAccountsPanel.Children.Add(CreatePillButton("+ 添加账户", current == null, () =>
            {
                _selectedPlanAccount = null;
                SyncPlanUI();
            }));
        }

        // Edit #4: Bespoke Designer Floating Dropdown for ChatGPT Models
        var models = plan.Models.Length > 0 ? plan.Models
            : (connected && current!.Model.Length > 0 ? new[] { current.Model } : Array.Empty<string>());
        bool hasModelSlug = connected && !string.IsNullOrEmpty(active?.Model) || models.Length > 0;
        string selectedModel = connected && !string.IsNullOrEmpty(active?.Model)
            ? active.Model
            : (models.Length > 0 ? models[0] : "连接后可选择文字模型");

        ModelDropdownToggle.Tag = selectedModel;
        ModelDropdownToggle.FontFamily = (FontFamily)FindResource(hasModelSlug ? "MonoFace" : "UiFace");
        ModelDropdownToggle.IsEnabled = connected && _planBusy == null;
        if (!ModelDropdownToggle.IsEnabled) CloseModelDropdown();
        PlanRefreshBtn.IsEnabled = connected && _planBusy == null;
        RebuildModelDropdownItems(models, active?.Model ?? "");

        if (_planBusy == null)
        {
            PlanConnectBtn.Content = connected ? "重新授权" : current == null && accounts.Length > 0 ? "登录新账户" : "连接 ChatGPT";
            PlanConnectBtn.Visibility = connected && models.Length > 0 ? Visibility.Collapsed : Visibility.Visible;
            if (current?.Access.Length > 0 && !current.Allowed)
                SetPlanInfo("未获准使用订阅，请重新授权。");
            else
                SetPlanInfo("");
        }
    }

    private void RebuildModelDropdownItems(string[] models, string activeModel)
    {
        ModelDropdownItems.Children.Clear();
        if (models.Length == 0)
        {
            ModelDropdownItems.Children.Add(new TextBlock
            {
                Text = "暂无可用模型，请点击右上角刷新",
                FontSize = 11.5,
                Foreground = (Brush)FindResource("MutedBrush"),
                Margin = new Thickness(8, 8, 8, 8)
            });
            return;
        }

        foreach (var model in models)
        {
            bool chosen = model == activeModel;
            var row = new DockPanel { LastChildFill = true };
            if (chosen)
            {
                var check = new System.Windows.Shapes.Path
                {
                    Data = Geometry.Parse("M1,5.5 L4.2,8.7 L10.5,1.5"),
                    Stroke = (Brush)FindResource("OkBrush"),
                    StrokeThickness = 1.9,
                    StrokeStartLineCap = PenLineCap.Round,
                    StrokeEndLineCap = PenLineCap.Round,
                    StrokeLineJoin = PenLineJoin.Round,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(8, 0, 2, 0)
                };
                DockPanel.SetDock(check, Dock.Right);
                row.Children.Add(check);
            }
            var lbl = new TextBlock
            {
                Text = model,
                FontFamily = (FontFamily)FindResource("MonoFace"),
                FontSize = 12.5,
                FontWeight = chosen ? FontWeights.SemiBold : FontWeights.Normal,
                Foreground = (Brush)FindResource(chosen ? "InkBrush" : "Ink2Brush"),
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            row.Children.Add(lbl);

            var itemBtn = new Button
            {
                Content = row,
                Height = 34,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Padding = new Thickness(10, 0, 10, 0),
                Margin = new Thickness(0, 1, 0, 1),
                Background = chosen ? (Brush)FindResource("PopupSelectedBrush") : Brushes.Transparent,
                Cursor = System.Windows.Input.Cursors.Hand
            };
            // Custom crisp rounded template so hover feels like Apple / Linear popover
            var tpl = new ControlTemplate(typeof(Button));
            var borderFactory = new FrameworkElementFactory(typeof(Border), "RowBg");
            borderFactory.SetValue(Border.CornerRadiusProperty, new CornerRadius(9));
            borderFactory.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(Button.BackgroundProperty));
            borderFactory.SetValue(Border.PaddingProperty, new TemplateBindingExtension(Button.PaddingProperty));
            var cp = new FrameworkElementFactory(typeof(ContentPresenter));
            cp.SetValue(ContentPresenter.VerticalAlignmentProperty, VerticalAlignment.Center);
            borderFactory.AppendChild(cp);
            tpl.VisualTree = borderFactory;
            var hoverTrig = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
            hoverTrig.Setters.Add(new Setter(Border.BackgroundProperty, (Brush)FindResource("CardHoverBrush"), "RowBg"));
            tpl.Triggers.Add(hoverTrig);
            itemBtn.Template = tpl;

            string targetModel = model;
            itemBtn.Click += (_, _) =>
            {
                CloseModelDropdown();
                if (_planBusy != null) return;
                try
                {
                    _space.Plan.Choose(targetModel);
                    SyncPlanUI();
                    Notify($"已切换模型：{targetModel}");
                }
                catch
                {
                    SyncPlanUI();
                    SetPlanInfo("无法保存模型选择。");
                }
            };
            ModelDropdownItems.Children.Add(itemBtn);
        }
    }

    internal void CloseModelDropdown()
    {
        ModelDropdownPopup.IsOpen = false;
        ModelDropdownToggle.IsChecked = false;
    }

    internal void PreviewModelDropdown(string[] models, string activeModel)
    {
        ModelDropdownToggle.Tag = activeModel;
        ModelDropdownToggle.FontFamily = (FontFamily)FindResource("MonoFace");
        ModelDropdownToggle.IsEnabled = true;
        PlanRefreshBtn.IsEnabled = true;
        RebuildModelDropdownItems(models, activeModel);
    }

    private void ModelDropdownPreviewDown(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (ModelDropdownPopup.IsOpen || Environment.TickCount64 - _modelPopupClosedOnToggleAt < 180)
        {
            _modelPopupClosedOnToggleAt = 0;
            ModelDropdownPopup.IsOpen = false;
            ModelDropdownToggle.IsChecked = false;
            e.Handled = true;
        }
    }

    private void ModelDropdownOpened(object sender, RoutedEventArgs e) => ModelDropdownPopup.IsOpen = true;
    private void ModelDropdownClosed(object sender, RoutedEventArgs e) => ModelDropdownPopup.IsOpen = false;
    private void ModelPopupClosed(object? sender, EventArgs e)
    {
        if (ModelDropdownToggle.IsMouseOver)
            _modelPopupClosedOnToggleAt = Environment.TickCount64;
        ModelDropdownToggle.IsChecked = false;
    }

    private Button CreatePillButton(string text, bool selected, Action click)
    {
        var btn = new Button
        {
            Content = text,
            Height = 26,
            Padding = new Thickness(10, 0, 10, 0),
            Margin = new Thickness(0, 0, 6, 4),
            FontSize = 11.5,
            FontWeight = selected ? FontWeights.SemiBold : FontWeights.Normal,
            Background = (Brush)FindResource(selected ? "PrimaryBrush" : "SurfaceBrush"),
            Foreground = (Brush)FindResource(selected ? "PrimaryFgBrush" : "Ink2Brush"),
            BorderBrush = (Brush)FindResource(selected ? "PrimaryBrush" : "BorderBrush"),
            BorderThickness = new Thickness(1)
        };
        btn.Click += (_, _) => click();
        return btn;
    }

    private void SetPlanInfo(string text)
    {
        PlanInfoText.Text = text;
        PlanInfoText.Visibility = string.IsNullOrEmpty(text) ? Visibility.Collapsed : Visibility.Visible;
    }

    private async Task RunPlanAsync(Func<CancellationToken, Task<string>> action, string message, int seconds)
    {
        if (_planBusy != null) { _planBusy.Cancel(); return; }
        CloseModelDropdown();
        using var cancel = _planBusy = new CancellationTokenSource(TimeSpan.FromSeconds(seconds));
        PlanLogoutBtn.IsEnabled = PlanAccountsPanel.IsEnabled = ModelDropdownToggle.IsEnabled = false;
        PlanConnectBtn.Visibility = Visibility.Visible;
        PlanConnectBtn.Content = "取消";
        SetPlanInfo(message);
        string outcome;
        try { outcome = await action(cancel.Token); }
        catch (Exception ex) { outcome = PlanException.Explain(ex); }
        finally
        {
            _planBusy = null;
            PlanLogoutBtn.IsEnabled = PlanAccountsPanel.IsEnabled = true;
            LoadAI();
            SyncConnectionBadge();
            SyncPlanUI();
            RefreshLexiconList();
        }
        if (!string.IsNullOrEmpty(outcome)) SetPlanInfo(outcome);
    }

    private async void ConnectPlanClick(object sender, RoutedEventArgs e)
    {
        var previous = _selectedPlanAccount;
        await RunPlanAsync(async ct =>
        {
            await _space.Plan.LoginAsync(previous, uri => Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true }), ct);
            return _space.Plan.Ready ? "ChatGPT 订阅已连接。" : "已完成授权，请刷新模型。";
        }, "请在系统浏览器中完成授权…", 180);
    }

    private async void ReloadPlanClick(object sender, RoutedEventArgs e) =>
        await RunPlanAsync(async ct => { await _space.Plan.ReloadAsync(ct); return "模型列表已更新。"; }, "正在刷新模型…", 20);

    private async void SignOutPlanClick(object sender, RoutedEventArgs e)
    {
        if (_selectedPlanAccount is not { } account) return;
        await RunPlanAsync(async ct => await _space.Plan.SignOutAsync(account, ct)
            ? "已退出，本机记忆已保留。" : "本机已退出，请在 ChatGPT 设置中断开连接。", "正在退出…", 12);
    }

    private void UsageClick(object sender, RoutedEventArgs e)
    {
        var err = AccountWindow.OpenUsage();
        if (!string.IsNullOrEmpty(err)) Notify(err);
    }

    private bool RequirePlan()
    {
        if (_ai != null) return true;
        SelectPage("Settings");
        Notify("请先连接 ChatGPT 订阅");
        return false;
    }

    private void LearnClick(object sender, RoutedEventArgs e)
    {
        if (Busy) return;
        string before = _hasResult ? _original : "";
        string after = _hasResult ? Editor.Text : "";
        OpenLexiconFromEdit(before, after);
    }

    private void ToggleCommand(object sender, RoutedEventArgs e)
    {
        if (CommandMode.IsChecked == true && _ai == null)
        {
            CommandMode.IsChecked = false;
            RequirePlan();
            return;
        }
        Notify(SavePreferences(_prefs with { VoiceCommands = CommandMode.IsChecked == true }) ?? "");
    }

    private void SetMode(object sender, RoutedEventArgs e)
    {
        if (Busy) return;
        var mode = Enum.Parse<DictationMode>((string)((RadioButton)sender).Tag);
        Notify(SavePreferences(_prefs with { Mode = mode }) ?? "");
    }

    private void Revert(object sender, RoutedEventArgs e)
    {
        if (!Busy && _revert.Length != 0)
        {
            (Editor.Text, _revert) = (_revert, Editor.Text);
            _original = Editor.Text;
            RevertBtn.Visibility = _revert != Editor.Text ? Visibility.Visible : Visibility.Collapsed;
            Notify("已还原");
        }
    }

    private void CancelArrangeClick(object sender, RoutedEventArgs e) => _editing?.Cancel();

    private async void EditClick(object sender, RoutedEventArgs e)
    {
        if (Busy || !RequirePlan()) return;
        await EditAsync(Enum.Parse<EditTask>((string)((Button)sender).Tag));
    }

    internal async Task EditAsync(EditTask task)
    {
        if (Busy || _ai == null) return;
        string before = Editor.Text;
        using var edit = _editing = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        _control.Dispose();
        TopNav.IsEnabled = Clear.IsEnabled = Again.IsEnabled = Coach.IsEnabled = Copy.IsEnabled = RevertBtn.IsEnabled = false;
        foreach (UIElement child in ArrangeStrip.Children)
            if (child != ArrangeCancelBtn) child.IsEnabled = false;
        ArrangeCancelBtn.Visibility = Visibility.Visible;
        Editor.IsReadOnly = true;
        Notify("正在使用 ChatGPT 整理…");
        try
        {
            var next = await _ai.EditAsync(before, _scene, task, edit.Token);
            edit.Token.ThrowIfCancellationRequested();
            if (_exiting || Editor.Text != before || string.IsNullOrWhiteSpace(next)) return;
            Display(next);
            _revert = before;
            RevertBtn.Visibility = Visibility.Visible;
            Notify("已整理，可点击「还原」恢复");
        }
        catch (Exception ex) { Notify(PlanException.Explain(ex)); }
        finally
        {
            _editing = null;
            TopNav.IsEnabled = Clear.IsEnabled = Again.IsEnabled = Coach.IsEnabled = Copy.IsEnabled = RevertBtn.IsEnabled = true;
            foreach (UIElement child in ArrangeStrip.Children)
                if (child != ArrangeCancelBtn) child.IsEnabled = true;
            ArrangeCancelBtn.Visibility = Visibility.Collapsed;
            Editor.IsReadOnly = false;
            Arm();
        }
    }

    private void ToggleContinuous()
    {
        if (_run != null) { End(false); return; }
        _ = BeginAsync(false, continuous: true);
    }
}
