using System.Net.Http;
using System.Windows;
using System.Windows.Threading;
using Keyless.Core;
using Microsoft.Win32;

namespace Keyless.App;

public partial class CloudWindow
{
    private sealed class BillingLogin
    {
        public string Access { get; init; } = "";
        public string Secret { get; init; } = "";
    }

    private ProtectedStore<BillingLogin>? _billingFile;
    private BillingLogin? _billing;
    private CodexQuota? _quota;
    private DoubaoBill? _bill;
    private string _quotaStatus = "等待同步", _billStatus = "";
    private DateTimeOffset _nextQuota, _nextBill;
    private readonly DispatcherTimer _usageTimer = new() { Interval = TimeSpan.FromMinutes(1) };
    private readonly CancellationTokenSource _syncStop = new();
    private bool _syncing;

    private void InitSync(string root)
    {
        _billingFile = new(Path.Combine(root, "billing.dat"));
        try
        {
            if (_billingFile.Read() is { Access.Length: > 0, Secret.Length: > 0 } login) _billing = login;
        }
        catch (Exception ex) when (ConnectionStore.StorageError(ex)) { _billStatus = "请重新授权"; }
        if (!_shell || !_useDevice) return;
        _usageTimer.Tick += (_, _) =>
        {
            if (!_exiting) _ = SyncUsageAsync();
        };
        Loaded += (_, _) =>
        {
            _usageTimer.Start();
            _ = SyncUsageAsync();
        };
    }

    private void StopUsageSync()
    {
        _usageTimer.Stop();
        _syncStop.Cancel();
        _syncStop.Dispose();
    }

    private static string CodexBinary()
    {
        // Prefer the signed Windows Store installation. Never search the working directory.
        using var packages = Registry.CurrentUser.OpenSubKey(
            @"Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\Repository\Packages");
        if (packages != null)
        {
            foreach (var name in packages.GetSubKeyNames().Where(n => n.StartsWith("OpenAI.Codex_") &&
                n.EndsWith("__2p2nqsd0c76g0")).OrderDescending())
            {
                using var key = packages.OpenSubKey(name);
                if (key?.GetValue("PackageRootFolder") is not string path) continue;
                var file = Path.Combine(path, "app", "resources", "codex.exe");
                if (File.Exists(file)) return file;
            }
        }
        foreach (var folder in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';'))
        {
            if (!Path.IsPathFullyQualified(folder) || folder.StartsWith(@"\\", StringComparison.Ordinal)) continue;
            var file = Path.Combine(folder, "codex.exe");
            if (File.Exists(file)) return file;
        }
        throw new FileNotFoundException();
    }

    internal static Task<CodexQuota> QueryCodexAsync(CancellationToken ct) =>
        Task.Run(() => CodexQuota.ReadAsync(CodexBinary(), ct), ct);

    private async Task ReadQuotaAsync()
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_syncStop.Token);
        timeout.CancelAfter(TimeSpan.FromSeconds(25));
        _nextQuota = DateTimeOffset.UtcNow.AddMinutes(5);
        _quotaStatus = "同步中";
        try
        {
            _quota = await QueryCodexAsync(timeout.Token);
            _quotaStatus = "";
            foreach (var window in new[] { _quota.Primary, _quota.Secondary })
                if (window?.Reset is { } reset && reset > DateTimeOffset.UtcNow && reset < _nextQuota) _nextQuota = reset;
        }
        catch (FileNotFoundException) { _quota = null; _quotaStatus = "未找到 Codex"; }
        catch (InvalidDataException) { _quota = null; _quotaStatus = "请检查 Codex 登录"; }
        catch (Exception) { _quota = null; _quotaStatus = "同步失败"; }
        if (!_exiting) RenderUsage();
    }

    private async Task ReadBillAsync(BillingLogin login, bool connect)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_syncStop.Token);
        timeout.CancelAfter(TimeSpan.FromSeconds(35));
        _billStatus = "同步中";
        _nextBill = DateTimeOffset.UtcNow.AddMinutes(30);
        try
        {
            var bill = await VolcBilling.ReadAsync(login.Access, login.Secret, timeout.Token);
            if (_exiting) return;
            if (connect)
            {
                _billingFile!.Save(login);
                _billing = login;
                CloseBillingForm();
            }
            _bill = bill;
            _billStatus = "";
        }
        catch (Exception ex)
        {
            _bill = null;
            _billStatus = ex switch
            {
                HttpRequestException { StatusCode: not null } => "请检查密钥和账单权限",
                OperationCanceledException => "同步超时",
                _ => "账单同步失败"
            };
            if (connect && !_exiting) Notify(_billStatus);
        }
    }

    private async Task SyncUsageAsync(bool force = false, BillingLogin? login = null)
    {
        if (_syncing || _exiting) return;
        var now = DateTimeOffset.UtcNow;
        var account = login ?? _billing;
        bool quota = login == null && (force || now >= _nextQuota ||
            _quota?.Primary.Reset is { } reset && reset > _quota.ReadAt && reset <= now);
        bool bill = account != null && (force || now >= _nextBill || _bill != null && _bill.Period != VolcBilling.CurrentPeriod);
        if (!quota && !bill) return;
        _syncing = true;
        RefreshUsage.IsEnabled = false;
        if (UsageSection.Child != null) Costs.BillingSave.IsEnabled = Costs.DisconnectBilling.IsEnabled = false;
        try
        {
            var q = quota ? ReadQuotaAsync() : Task.CompletedTask;
            var b = bill ? ReadBillAsync(account!, login != null) : Task.CompletedTask;
            RenderUsage();
            await Task.WhenAll(q, b);
        }
        finally
        {
            _syncing = false;
            RefreshUsage.IsEnabled = true;
            if (UsageSection.Child != null) Costs.BillingSave.IsEnabled = Costs.DisconnectBilling.IsEnabled = true;
            if (!_exiting) RenderUsage();
        }
    }

    private void RefreshUsageClick(object sender, RoutedEventArgs e) => _ = SyncUsageAsync(true);

    private void OpenBilling(object sender, RoutedEventArgs e)
    {
        if (Costs.BillingForm.IsVisible) { CloseBillingForm(); return; }
        Costs.BillingForm.Visibility = Visibility.Visible;
        Costs.BillingToggle.Content = "取消";
        Costs.BillingAccess.Focus();
    }

    private void CloseBillingForm()
    {
        if (UsageSection.Child == null) return;
        Costs.BillingAccess.Clear();
        Costs.BillingSecret.Clear();
        Costs.BillingForm.Visibility = Visibility.Collapsed;
        Costs.BillingToggle.Content = _billing == null ? "连接账单" : "更换授权";
    }

    private async void AuthorizeBilling(object sender, RoutedEventArgs e)
    {
        var login = new BillingLogin { Access = Costs.BillingAccess.Password.Trim(), Secret = Costs.BillingSecret.Password.Trim() };
        if (login.Access.Length == 0 || login.Secret.Length == 0 ||
            !login.Access.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_'))
        { Notify("请填写有效的账单 Access Key 与 Secret Key"); return; }
        Costs.BillingToggle.IsEnabled = false;
        await SyncUsageAsync(true, login);
        Costs.BillingToggle.IsEnabled = true;
    }

    private void ForgetBilling(object sender, RoutedEventArgs e)
    {
        if (_syncing) return;
        try { _billingFile!.Save(new()); }
        catch (Exception ex) when (ConnectionStore.StorageError(ex)) { Notify("无法清除账单授权"); return; }
        _billing = null;
        _bill = null;
        _billStatus = "";
        CloseBillingForm();
        RenderUsage();
    }

    // Only the snapshot is shared with the offline rendering probe, never account keys.
    internal void DisplaySnapshot(CodexQuota quota, DoubaoBill? bill)
    {
        _quota = quota;
        _quotaStatus = "";
        _bill = bill;
        RenderUsage();
    }

    private void RenderUsage()
    {
        static string Period(QuotaWindow w) => w.Minutes switch
        {
            10080 => "每周", 0 => "当前周期", var m when m % 60 == 0 => $"{m / 60} 小时", var m => $"{m} 分钟"
        };
        // Keep the full Chinese period in the details and tooltip.
        static string ShortPeriod(QuotaWindow w) => w.Minutes switch
        {
            0 => "当前", 10080 => "7d", var m when m % 60 == 0 => $"{m / 60}h", var m => $"{m}min"
        };
        static string Reset(QuotaWindow w) => w.Reset is { } time ? $"{time.LocalDateTime:MM-dd HH:mm} 重置" : "";
        static string Stamp(DateTimeOffset at) => $"{at.LocalDateTime:HH:mm} 同步";
        static string Price(decimal v) => v is > 0 and < 0.01m ? "< ¥0.01" : $"¥{v:N2}";
        var a = _quota?.Primary;
        var b = _quota?.Secondary;
        GptRow.ToolTip = "本机 Codex 账户 · " + (a == null ? _quotaStatus :
            $"{Period(a)}剩余 {a.Remaining:0.#}% " + (b == null ? "" : $"· {Period(b)}剩余 {b.Remaining:0.#}%"));
        GptBrief.Text = a == null ? _quotaStatus : "剩余";
        GptLine.Visibility = a == null ? Visibility.Collapsed : Visibility.Visible;
        WeekLine.Visibility = b == null ? Visibility.Collapsed : Visibility.Visible;
        if (a != null)
        {
            GptLabel.Text = ShortPeriod(a);
            GptNumber.Text = $"{a.Remaining:0.#}%";
        }
        if (b != null)
        {
            WeekLabel.Text = ShortPeriod(b);
            WeekNumber.Text = $"{b.Remaining:0.#}%";
            WeekBar.Value = b.Remaining;
        }
        GptBar.Value = a?.Remaining ?? 0;
        GptBar.Visibility = a == null ? Visibility.Collapsed : Visibility.Visible;
        var bill = _bill?.Period == VolcBilling.CurrentPeriod ? _bill : null;
        string state = _billStatus.Length > 0 ? _billStatus : bill == null ? "待授权" : bill.Matched == 0 ? "暂无账单" : Price(bill.Amount);
        SeedBrief.Text = state.Length > 8 && _billStatus.Length > 0 ? "同步异常" : state;
        SeedRow.ToolTip = "豆包 · 本月已出账应付金额  " + state;

        if (UsageSection.Child == null) return;
        var codexEmail = _quota?.AccountEmail;
        var connectedEmail = _ai == null ? null : _space.Plan.Profiles.Active?.Email;
        bool comparable = !string.IsNullOrEmpty(codexEmail) && !string.IsNullOrEmpty(connectedEmail);
        Costs.IdentityHint.Text = comparable
            ? (string.Equals(codexEmail, connectedEmail, StringComparison.OrdinalIgnoreCase)
                ? "浏览器授权的邮箱与本机 Codex 相同。" : "浏览器授权的邮箱与本机 Codex 不同。") + "切换网页账号后需重新授权。"
            : "文字整理使用浏览器授权的账号。切换账号后需重新授权。";
        Costs.PrimaryBar.Value = GptBar.Value;
        Costs.PrimaryRow.Visibility = GptBar.Visibility;
        Costs.SecondaryRow.Visibility = b == null ? Visibility.Collapsed : Visibility.Visible;
        if (a != null)
        {
            Costs.PrimaryPeriod.Text = Period(a);
            Costs.PrimaryReset.Text = Reset(a);
            Costs.PrimaryValue.Text = $"{a.Remaining:0.#}%";
        }
        if (b != null)
        {
            Costs.SecondaryPeriod.Text = Period(b);
            Costs.SecondaryReset.Text = Reset(b);
            Costs.SecondaryValue.Text = $"{b.Remaining:0.#}%";
            Costs.SecondaryBar.Value = b.Remaining;
        }
        Costs.QuotaStamp.Text = _quota == null || _quotaStatus.Length > 0 ? _quotaStatus : Stamp(_quota.ReadAt);
        Costs.BillTotal.Text = state;
        Costs.BillTotal.FontSize = bill?.Matched > 0 && _billStatus.Length == 0 ? 23 : 16;
        Costs.BillStamp.Text = bill != null && _billStatus.Length == 0 ? Stamp(bill.ReadAt) : "火山引擎";
        Costs.BillBreakdown.Visibility = bill?.Matched > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (bill != null) Costs.BillBreakdown.Text = $"语音  {Price(bill.Voice)}     文字  {Price(bill.Text)}";
        Costs.DisconnectBilling.Visibility = _billing == null ? Visibility.Collapsed : Visibility.Visible;
        if (Costs.BillingForm.Visibility != Visibility.Visible) Costs.BillingToggle.Content = _billing == null ? "连接账单" : "更换授权";
    }
}
