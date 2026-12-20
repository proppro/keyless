using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using Keyless.Core;

namespace Keyless.App;

public partial class AccountWindow : Window
{
    private readonly ChatPlan _plan;
    private bool _updating;
    private CancellationTokenSource? _busy;
    private PlanAccount? Selection => Profiles.SelectedIndex >= 0 && Profiles.SelectedIndex < _plan.Profiles.Accounts.Length ?
        _plan.Profiles.Accounts[Profiles.SelectedIndex] : null;

    internal AccountWindow(ChatPlan plan)
    {
        _plan = plan;
        InitializeComponent();
        Sync();
        Closing += (_, e) =>
        {
            if (_busy == null) return;
            e.Cancel = true;
            _busy.Cancel();
        };
    }

    internal static string OpenUsage()
    {
        try { Process.Start(new ProcessStartInfo("https://chatgpt.com/settings/usage") { UseShellExecute = true }); }
        catch { return "请在 ChatGPT 的设置中打开用量页面。"; }
        return "";
    }
    private void Usage(object sender, RoutedEventArgs e)
    {
        if (OpenUsage() is { Length: > 0 } error) Info.Text = error;
    }

    private void Sync()
    {
        _updating = true;
        var accounts = _plan.Profiles.Accounts;
        var active = _plan.Profiles.Active;
        Profiles.ItemsSource = accounts.Select(a => (active == a ? "当前 · " : "") + a.Label).Append("添加其他账户").ToArray();
        AccountsBox.Visibility = accounts.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        Profiles.SelectedIndex = active == null ? 0 : Array.IndexOf(accounts, active);
        Models.ItemsSource = _plan.Models.Length > 0 ? _plan.Models :
            active?.Model.Length > 0 ? new[] { active.Model } : Array.Empty<string>();
        Models.SelectedItem = active?.Model;
        _updating = false;
        ShowChoice();
    }

    private void Selected(object sender, SelectionChangedEventArgs e)
    {
        if (!_updating) ShowChoice();
    }

    private void ShowChoice()
    {
        var account = Selection;
        bool connected = account?.Allowed == true && account == _plan.Profiles.Active;
        Logout.Visibility = account?.Access.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        Refresh.Visibility = connected ? Visibility.Visible : Visibility.Collapsed;
        ModelBox.Visibility = connected && account!.Model.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        StateDot.Fill = (System.Windows.Media.Brush)FindResource(connected ? "Success" : "Muted");
        StateLabel.Text = connected ? "已连接" : account == null ? "尚未连接" : "需要授权";
        Summary.Text = connected ? "听写时可使用智能纠错、深度排版和个人记忆。" :
            "连接后可使用智能纠错和个人记忆。基础听写无需登录。";
        Login.Content = connected ? "重新授权" : "连接 ChatGPT";
        Login.Style = (Style)FindResource(connected ? "Reconnect" : "Action");
        Login.IsDefault = !connected;
        Info.Text = connected ? (account!.Model.Length > 0 ? "选择模型后自动保存。" : "请刷新模型列表。") :
            account?.Access.Length > 0 && !account.Allowed ? "未获准使用订阅，请重新授权。" : "在系统浏览器中授权，无需 OpenAI API Key。";
    }

    private void Choose(object sender, SelectionChangedEventArgs e)
    {
        if (_updating || Models.SelectedItem is not string choice) return;
        try { _plan.Choose(choice); }
        catch { Sync(); Info.Text = "无法保存模型选择。"; }
    }

    private async Task Run(Func<CancellationToken, Task<string>> action, string message, int seconds)
    {
        if (_busy != null) { _busy.Cancel(); return; }
        using var cancel = _busy = new CancellationTokenSource(TimeSpan.FromSeconds(seconds));
        Options.IsEnabled = Refresh.IsEnabled = Logout.IsEnabled = false;
        Login.Content = "取消";
        Login.Style = (Style)FindResource("Action");
        Info.Text = message;
        string outcome;
        try { outcome = await action(cancel.Token); }
        catch (Exception ex) { outcome = PlanException.Explain(ex); }
        finally
        {
            _busy = null;
            Options.IsEnabled = Refresh.IsEnabled = Logout.IsEnabled = true;
            Sync();
        }
        Info.Text = outcome;
    }

    private async void Connect(object sender, RoutedEventArgs e)
    {
        var previous = Selection;
        await Run(async ct =>
        {
            await _plan.LoginAsync(previous, uri => Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true }), ct);
            return _plan.Ready ? "已连接，智能处理使用 ChatGPT 订阅。" : "已完成授权，请刷新模型列表。";
        }, "请在浏览器中完成授权…", 180);
    }

    private async void Reload(object sender, RoutedEventArgs e) =>
        await Run(async ct => { await _plan.ReloadAsync(ct); return "模型已更新。"; }, "正在刷新…", 20);

    private async void SignOut(object sender, RoutedEventArgs e)
    {
        if (Selection is not { } account) return;
        await Run(async ct => await _plan.SignOutAsync(account, ct)
            ? "已退出，保留本机记忆。" : "本机已退出。远程注销未确认，请在 ChatGPT 设置中断开连接。",
            "正在退出…", 12);
    }
}
