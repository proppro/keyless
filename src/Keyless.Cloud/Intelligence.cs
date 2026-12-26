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
    private bool _planCancellable;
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
        LoadVocabulary();
        _ai = null;
        try { _ai = _space.Open(); }
        catch (Exception) { Notify("订阅或个人记忆无法读取，保留千问听写。"); }
    }

    private void SyncPlanUI(bool refreshPool = true)
    {
        var plan = _space.Plan;
        var accounts = plan.Profiles.Accounts;
        if (refreshPool) RefreshPool();
        var active = plan.Profiles.Active;
        bool connected = active?.Allowed == true;

        if (ModelPicker.Child == null)
        {
            if (_settingsPage == "PlanAccount") SyncAccountPageUI(accounts, active, connected);
            return;
        }

        // Clean header: green dot only when connected (no redundant "已连接" text); email on hover
        Models.PlanDot.Fill = (Brush)FindResource(connected ? "OkBrush" : "MutedBrush");
        Models.PlanSummary.Text = connected ? "已连接" : active?.Access.Length > 0 ? "需重新授权" : "连接";
        Models.PlanStateLabel.Foreground = (Brush)FindResource("MutedBrush");
        Models.PlanStateLabel.Text = connected ? "" : active?.Access.Length > 0 ? "需重新授权" : "未连接";
        Models.PlanStateLabel.Visibility = connected ? Visibility.Collapsed : Visibility.Visible;
        Models.PlanHeaderRow.ToolTip = connected && !string.IsNullOrEmpty(active?.Email) ? active.Email : null;

        Models.PlanAccountBtn.Visibility = Visibility.Visible;
        Models.PlanLogoutBtn.Visibility = active?.Access.Length > 0 ? Visibility.Visible : Visibility.Collapsed;

        // Compact Designer Floating Dropdown for ChatGPT Models
        var models = plan.Models.Length > 0 ? plan.Models
            : (connected && active!.Model.Length > 0 ? new[] { active.Model } : Array.Empty<string>());
        bool hasModelSlug = (connected && !string.IsNullOrEmpty(active?.Model)) || models.Length > 0;
        string selectedModel = connected && !string.IsNullOrEmpty(active?.Model)
            ? active.Model
            : (models.Length > 0 ? models[0] : "连接后选模型");

        Models.ModelDropdownToggle.Tag = selectedModel;
        Models.ModelDropdownToggle.FontFamily = (FontFamily)FindResource(hasModelSlug ? "MonoFace" : "UiFace");
        Models.ModelDropdownToggle.IsEnabled = connected && _planBusy == null;
        if (!Models.ModelDropdownToggle.IsEnabled) CloseModelDropdown();
        Models.PlanRefreshBtn.IsEnabled = connected && _planBusy == null;
        RebuildModelDropdownItems(models, active?.Model ?? "");

        if (_planBusy == null)
        {
            Models.PlanConnectBtn.Content = connected ? "重新授权" : "连接 ChatGPT";
            Models.PlanConnectBtn.Visibility = connected && models.Length > 0 ? Visibility.Collapsed : Visibility.Visible;
            if (active?.Access.Length > 0 && !active.Allowed)
                SetPlanInfo("未获准使用订阅，请重新授权。");
            else
                SetPlanInfo("");
        }

        SyncAccountPageUI(accounts, active, connected);
    }

    private void SyncAccountPageUI(PlanAccount[] accounts, PlanAccount? active, bool connected)
    {
        if (AccountCurrentTitle == null) return;

        AccountCurrentDot.Fill = (Brush)FindResource(connected ? "OkBrush" : "MutedBrush");
        if (connected && active != null)
        {
            AccountCurrentTitle.Text = string.IsNullOrEmpty(active.Email) ? "ChatGPT 账户" : active.Email;
            AccountCurrentSub.Text = string.IsNullOrEmpty(active.Model) ? "已授权使用订阅" : $"当前模型 · {active.Model}";
        }
        else if (active != null && active.Access.Length > 0)
        {
            AccountCurrentTitle.Text = string.IsNullOrEmpty(active.Email) ? "ChatGPT 账户" : active.Email;
            AccountCurrentSub.Text = "授权已失效，请更新授权";
        }
        else
        {
            AccountCurrentTitle.Text = "尚未登录 ChatGPT";
            AccountCurrentSub.Text = "登录后可使用智能整理与个人记忆";
        }

        AccountReauthBtn.Visibility = active != null && _planBusy == null ? Visibility.Visible : Visibility.Collapsed;

        AccountListPanel.Children.Clear();
        AccountSavedCard.Visibility = accounts.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        for (int i = 0; i < accounts.Length; i++)
        {
            var acc = accounts[i];
            bool isActive = acc == active && acc.Allowed;
            AccountListPanel.Children.Add(CreateAccountRow(acc, isActive, last: i == accounts.Length - 1));
        }

        if (_planBusy == null)
        {
            AccountAddBtn.Content = accounts.Length > 0 ? "添加账号" : "连接 ChatGPT";
            AccountAddBtn.IsEnabled = true;
            AccountInfoText.Text = "";
            AccountInfoText.Visibility = Visibility.Collapsed;
        }
    }

    private Border CreateAccountRow(PlanAccount acc, bool isActive, bool last)
    {
        var dock = new DockPanel { LastChildFill = true };
        var actions = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        DockPanel.SetDock(actions, Dock.Right);

        if (isActive)
        {
            var badge = new Border
            {
                Background = (Brush)FindResource("OkSoftBrush"),
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(8, 3, 8, 3),
                Margin = new Thickness(0, 0, 4, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock
                {
                    Text = "当前",
                    FontSize = 13,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = (Brush)FindResource("OkBrush")
                }
            };
            actions.Children.Add(badge);
        }
        else if (acc.Allowed)
        {
            var switchBtn = new Button
            {
                Content = "切换",
                Style = (Style)FindResource("AuraChip"),
                Background = (Brush)FindResource("SurfaceBrush"),
                Height = 25,
                Padding = new Thickness(10, 0, 10, 0),
                FontSize = 13,
                Margin = new Thickness(0, 0, 4, 0),
                IsEnabled = _planBusy == null
            };
            switchBtn.Click += async (_, _) => await SwitchAccountAsync(acc);
            actions.Children.Add(switchBtn);
        }
        else
        {
            var loginBtn = new Button
            {
                Content = "重新登录",
                Style = (Style)FindResource("AuraChip"),
                Background = (Brush)FindResource("SurfaceBrush"),
                Height = 25,
                Padding = new Thickness(10, 0, 10, 0),
                FontSize = 13,
                Margin = new Thickness(0, 0, 4, 0),
                IsEnabled = _planBusy == null
            };
            loginBtn.Click += async (_, _) => await LoginAccountAsync(acc);
            actions.Children.Add(loginBtn);
        }

        if (acc.Access.Length > 0)
        {
            var outBtn = new Button
            {
                Content = "退出",
                Height = 25,
                Padding = new Thickness(7, 0, 7, 0),
                FontSize = 13,
                IsEnabled = _planBusy == null
            };
            outBtn.Click += async (_, _) => await SignOutAccountAsync(acc);
            actions.Children.Add(outBtn);
        }

        dock.Children.Add(actions);

        var left = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        left.Children.Add(new Ellipse
        {
            Width = 6.5,
            Height = 6.5,
            Fill = (Brush)FindResource(isActive ? "OkBrush" : "MutedBrush"),
            Margin = new Thickness(0, 0, 8, 0),
            VerticalAlignment = VerticalAlignment.Center
        });

        var textStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        textStack.Children.Add(new TextBlock
        {
            Text = string.IsNullOrEmpty(acc.Email) ? "ChatGPT 账户" : acc.Email,
            FontSize = (double)FindResource("UiLabelSize"),
            FontWeight = isActive ? FontWeights.SemiBold : FontWeights.Normal,
            Foreground = (Brush)FindResource("InkBrush"),
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxWidth = 205
        });
        string shortId = acc.ClientId[^Math.Min(acc.ClientId.Length, 6)..];
        textStack.Children.Add(new TextBlock
        {
            Text = shortId + (acc.Model.Length > 0 ? $" · {acc.Model}" : ""),
            FontFamily = (FontFamily)FindResource("MonoFace"),
            FontSize = 12.5,
            Foreground = (Brush)FindResource("MutedBrush"),
            Margin = new Thickness(0, 1, 0, 0)
        });
        left.Children.Add(textStack);
        dock.Children.Add(left);

        return new Border
        {
            Background = Brushes.Transparent,
            BorderBrush = (Brush)FindResource("BorderBrush"),
            BorderThickness = last ? new Thickness(0) : new Thickness(0, 0, 0, 1),
            Padding = new Thickness(2, 9, 0, 9),
            Child = dock
        };
    }

    private void RebuildModelDropdownItems(string[] models, string activeModel)
    {
        Models.ModelDropdownItems.Children.Clear();
        if (models.Length == 0)
        {
            Models.ModelDropdownItems.Children.Add(new TextBlock
            {
                Text = "暂无可用模型，请点击右上角刷新",
                FontSize = 13,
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
                FontSize = (double)FindResource("UiLabelSize"),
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
                }
                catch
                {
                    SyncPlanUI();
                    SetPlanInfo("无法保存模型选择。");
                }
            };
            Models.ModelDropdownItems.Children.Add(itemBtn);
        }
    }

    internal void CloseModelDropdown()
    {
        if (ModelPicker.Child == null) return;
        Models.ModelDropdownPopup.IsOpen = false;
        Models.ModelDropdownToggle.IsChecked = false;
    }

    internal void PreviewModelDropdown(string[] models, string activeModel)
    {
        Models.PlanDot.Fill = (Brush)FindResource("OkBrush");
        Models.PlanSummary.Text = "已连接";
        Models.PlanStateLabel.Text = "";
        Models.PlanStateLabel.Visibility = Visibility.Collapsed;
        Models.PlanAccountBtn.Visibility = Visibility.Visible;
        Models.PlanLogoutBtn.Visibility = Visibility.Visible;
        Models.PlanConnectBtn.Visibility = Visibility.Collapsed;
        Models.ModelDropdownToggle.Tag = activeModel;
        Models.ModelDropdownToggle.FontFamily = (FontFamily)FindResource("MonoFace");
        Models.ModelDropdownToggle.IsEnabled = true;
        Models.PlanRefreshBtn.IsEnabled = true;
        RebuildModelDropdownItems(models, activeModel);
    }

    internal void PreviewAccountPage(PlanAccount[] accounts, PlanAccount? active)
    {
        SyncAccountPageUI(accounts, active, active?.Allowed == true);
    }

    private void ModelDropdownPreviewDown(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (Models.ModelDropdownPopup.IsOpen || Environment.TickCount64 - _modelPopupClosedOnToggleAt < 180)
        {
            _modelPopupClosedOnToggleAt = 0;
            CloseModelDropdown();
            e.Handled = true;
        }
    }

    private void ModelDropdownOpened(object sender, RoutedEventArgs e) => Models.ModelDropdownPopup.IsOpen = true;
    private void ModelDropdownClosed(object sender, RoutedEventArgs e) => Models.ModelDropdownPopup.IsOpen = false;
    private void ModelPopupClosed(object? sender, EventArgs e)
    {
        if (Models.ModelDropdownToggle.IsMouseOver)
            _modelPopupClosedOnToggleAt = Environment.TickCount64;
        Models.ModelDropdownToggle.IsChecked = false;
    }

    private void SetPlanInfo(string text)
    {
        Models.PlanInfoText.Text = text;
        Models.PlanInfoText.Visibility = string.IsNullOrEmpty(text) ? Visibility.Collapsed : Visibility.Visible;
        if (AccountInfoText != null)
        {
            AccountInfoText.Text = text;
            AccountInfoText.Visibility = string.IsNullOrEmpty(text) ? Visibility.Collapsed : Visibility.Visible;
        }
    }

    private async Task RunPlanAsync(Func<CancellationToken, Task<string>> action, string progressMessage, int seconds, bool allowCancel = false)
    {
        if (_planBusy != null)
        {
            if (_planCancellable) _planBusy.Cancel();
            return;
        }
        CloseModelDropdown();
        using var cancel = _planBusy = new CancellationTokenSource(TimeSpan.FromSeconds(seconds));
        _planCancellable = allowCancel;
        Models.PlanLogoutBtn.IsEnabled = Models.PlanAccountBtn.IsEnabled = Models.ModelDropdownToggle.IsEnabled = Models.PlanRefreshBtn.IsEnabled = false;
        AccountReauthBtn.IsEnabled = AccountListPanel.IsEnabled = false;
        if (allowCancel)
        {
            Models.PlanConnectBtn.Visibility = Visibility.Visible;
            Models.PlanConnectBtn.Content = "取消";
            AccountAddBtn.Content = "取消授权";
            AccountAddBtn.IsEnabled = true;
        }
        else
        {
            AccountAddBtn.IsEnabled = false;
        }
        if (!string.IsNullOrEmpty(progressMessage)) SetPlanInfo(progressMessage);
        string outcome;
        try { outcome = await action(cancel.Token); }
        catch (Exception ex) { outcome = PlanException.Explain(ex); }
        finally
        {
            _planBusy = null;
            _planCancellable = false;
            Models.PlanLogoutBtn.IsEnabled = Models.PlanAccountBtn.IsEnabled = true;
            AccountReauthBtn.IsEnabled = AccountListPanel.IsEnabled = AccountAddBtn.IsEnabled = true;
            LoadAI();
            SyncConnectionBadge();
            SyncPlanUI();
            RefreshLexiconList();
        }
        if (!string.IsNullOrEmpty(outcome)) SetPlanInfo(outcome);
    }

    private void OpenAccountPageClick(object sender, RoutedEventArgs e)
    {
        if (_planBusy != null || Busy) return;
        SelectPage("PlanAccount");
    }

    private void CloseAccountPageClick(object sender, RoutedEventArgs e)
    {
        if (_planBusy != null) return;
        OpenSettings("Plan");
    }

    private async Task LoginAccountAsync(PlanAccount? previous)
    {
        await RunPlanAsync(async ct =>
        {
            await _space.Plan.LoginAsync(previous, uri => Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true }), ct);
            return _space.Plan.Ready ? "" : "已完成授权，请刷新模型。";
        }, "请在系统浏览器中完成授权…", 180, allowCancel: true);
    }

    private async Task SwitchAccountAsync(PlanAccount account)
    {
        await RunPlanAsync(async ct =>
        {
            await _space.Plan.SwitchAsync(account, ct);
            return "";
        }, "", 20, allowCancel: false);
    }

    private async Task SignOutAccountAsync(PlanAccount account)
    {
        await RunPlanAsync(async ct => await _space.Plan.SignOutAsync(account, ct)
            ? "" : "本机已退出，请在 ChatGPT 设置中断开连接。", "", 12, allowCancel: false);
    }

    private async void ConnectPlanClick(object sender, RoutedEventArgs e) =>
        await LoginAccountAsync(_space.Plan.Profiles.Active);

    private async void ReauthCurrentAccountClick(object sender, RoutedEventArgs e) =>
        await LoginAccountAsync(_space.Plan.Profiles.Active);

    private async void LoginNewAccountClick(object sender, RoutedEventArgs e) =>
        await LoginAccountAsync(null);

    private async void ReloadPlanClick(object sender, RoutedEventArgs e) =>
        await RunPlanAsync(async ct =>
        {
            await _space.Plan.ReloadAsync(ct);
            return "";
        }, "", 20, allowCancel: false);

    private async void SignOutPlanClick(object sender, RoutedEventArgs e)
    {
        if (_space.Plan.Profiles.Active is not { } account) return;
        await SignOutAccountAsync(account);
    }

    private void UsageClick(object sender, RoutedEventArgs e)
    {
        try { Process.Start(new ProcessStartInfo("https://chatgpt.com/settings/usage") { UseShellExecute = true }); }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        { Notify("请在 ChatGPT 的设置中打开用量页面。"); }
    }

    private bool RequirePlan()
    {
        if (_ai != null) return true;
        OpenSettings("Plan");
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
        if (Options.CommandMode.IsChecked == true && EditorAI == null)
        {
            Options.CommandMode.IsChecked = false;
            OpenSettings("Ark");
            Notify("语音改写需要先启用在线整理模型");
            return;
        }
        Notify(SavePreferences(_prefs with { VoiceCommands = Options.CommandMode.IsChecked == true }) ?? "");
    }

    private void SetMode(object sender, RoutedEventArgs e)
    {
        if (Busy) return;
        ModeList.IsOpen = false;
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
        if (Busy) return;
        if (EditorAI == null) { OpenSettings("Ark"); Notify("请先选择在线整理模型"); return; }
        await EditAsync(Enum.Parse<EditTask>((string)((Button)sender).Tag));
    }

    internal async Task EditAsync(EditTask task)
    {
        if (Busy || EditorAI is not { } editorAI) return;
        string before = Editor.Text;
        using var edit = _editing = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        _control.Dispose();
        Mic.IsEnabled = ArrangeButton.IsEnabled = ExpandBtn.IsEnabled = Modes.IsEnabled = TopNav.IsEnabled = Clear.IsEnabled = Again.IsEnabled = Coach.IsEnabled = Copy.IsEnabled = RevertBtn.IsEnabled = false;
        foreach (UIElement child in ArrangeStrip.Children)
            if (child != ArrangeCancelBtn) child.IsEnabled = false;
        ArrangeCancelBtn.Visibility = Visibility.Visible;
        Editor.IsReadOnly = true;
        Notify("正在使用" + EditorName + "整理…");
        try
        {
            var next = await editorAI.EditAsync(before, _scene, task, edit.Token);
            edit.Token.ThrowIfCancellationRequested();
            if (_exiting || Editor.Text != before || string.IsNullOrWhiteSpace(next)) return;
            Display(next);
            _revert = before;
            RevertBtn.Visibility = Visibility.Visible;
            Notify("已整理，可点击「还原」恢复");
        }
        catch (Exception ex) { Notify(EditFailure(ex)); }
        finally
        {
            _editing = null;
            Mic.IsEnabled = ArrangeButton.IsEnabled = ExpandBtn.IsEnabled = Modes.IsEnabled = TopNav.IsEnabled = Clear.IsEnabled = Again.IsEnabled = Coach.IsEnabled = Copy.IsEnabled = RevertBtn.IsEnabled = true;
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
