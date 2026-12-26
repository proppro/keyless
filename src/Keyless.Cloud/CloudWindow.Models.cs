using System.Windows;
using Keyless.Core;

namespace Keyless.App;

public partial class CloudWindow
{
    private async void DownloadOffline(object sender, RoutedEventArgs e)
    {
        if (_download != null) { _download.Cancel(); return; }
        if (Busy) return;
        using var cancel = _download = new CancellationTokenSource(TimeSpan.FromMinutes(30));
        Models.OfflineGet.Content = "取消下载";
        Models.OfflineStatus.Text = "正在连接 GitHub…";
        var progress = new Progress<string>(s => { if (_download == cancel) Models.OfflineStatus.Text = s; });
        try
        {
            await Task.Run(() => OfflineSpeech.DownloadAsync(_offlineFolder, progress, cancel.Token));
            Models.OfflineStatus.Text = "已通过完整性校验，可以离线识别";
        }
        catch (OperationCanceledException) { Models.OfflineStatus.Text = "已取消下载"; }
        catch (Exception ex)
        {
            Models.OfflineStatus.Text = ex is InvalidDataException ? "模型校验未通过，请重试" : "下载失败，请检查 GitHub 连接和磁盘空间";
        }
        finally
        {
            _download = null;
            if (!_exiting) RefreshPool();
        }
    }

    private async void ConnectDeep(object sender, RoutedEventArgs e)
    {
        if (Busy) return;
        var key = Models.DeepKey.Password.Trim();
        if (key.Length == 0) key = _providers.DeepSeekKey;
        if (key.Length is 0 or > 2048 || key.Any(c => c is < '!' or > '~'))
        { Notify("请填写 DeepSeek API Key"); return; }
        using var check = _checking = new CancellationTokenSource(TimeSpan.FromSeconds(12));
        Models.DeepSave.IsEnabled = Models.DeepKey.IsEnabled = false;
        Models.DeepSave.Content = "验证中…";
        try
        {
            await DeepSeekEditor.VerifyAsync(key, check.Token);
            check.Token.ThrowIfCancellationRequested();
            if (_exiting || !Models.DeepPane.IsVisible) return;
            if (!SaveProviders(_providers with { DeepSeekKey = key, PreferDeepSeek = true, LocalOnly = false })) return;
            Models.DeepKey.Clear();
            Notify("已启用 DeepSeek 整理");
        }
        catch (OperationCanceledException) { if (!_exiting) Notify("验证已取消或超时"); }
        catch (Exception ex) { Notify(ex is PlanException ? ex.Message : "无法验证 DeepSeek，请检查网络"); }
        finally
        {
            _checking = null;
            Models.DeepSave.Content = "保存并使用";
            Models.DeepSave.IsEnabled = Models.DeepKey.IsEnabled = true;
            if (!_exiting) Idle();
        }
    }

    private void ForgetDeep(object sender, RoutedEventArgs e)
    {
        if (Busy || !SaveProviders(_providers with { DeepSeekKey = "", PreferDeepSeek = false,
            LocalOnly = _providers.LocalOnly || _providers.PreferDeepSeek })) return;
        Models.DeepKey.Clear();
        Notify("已清除 DeepSeek 密钥");
    }
}
