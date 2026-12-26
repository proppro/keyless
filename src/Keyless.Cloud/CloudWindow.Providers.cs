using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Keyless.Core;

namespace Keyless.App;

public partial class CloudWindow
{
    private sealed record Providers(string Speech = "", string Ark = "", string Model = DoubaoEditor.DefaultModel,
        bool PreferQwen = false, bool PreferGpt = false, bool LocalOnly = false,
        bool Offline = false, string DeepSeekKey = "", bool PreferDeepSeek = false, bool SeedHotwords = false);
    private sealed record Usage(string Month, long Ms = 0, long Input = 0, long Output = 0, long Calls = 0,
        long Tokens = 0, long DeepTokens = 0);
    private static string Month => DateTime.Now.ToString("yyyy-MM", CultureInfo.InvariantCulture);
    private (string Client, double Percent, DateTime Time)? _directQuota;
    private Providers _providers = new();
    private Usage _usage = new(Month);
    private ProtectedStore<Providers>? _providerStore;
    private ProtectedStore<Usage>? _usageStore;
    private PersonalAI? _seedEditor;
    private string _offlineFolder = "";
    private CancellationTokenSource? _download;
    private string EditorName => _seedEditor != null ? _providers.PreferDeepSeek ? "DeepSeek" : "豆包" : EditorAI == null ? "未启用" : "ChatGPT";
    private PersonalAI? EditorAI => _providers.LocalOnly ? null :
        _providers.PreferDeepSeek ? _seedEditor : _seedEditor ?? _ai;
    private string EditFailure(Exception ex) => _seedEditor == null ? PlanException.Explain(ex) :
        ex is PlanException p ? p.Message : EditorName + " 整理未完成，请检查密钥和网络。";

    private void InitProviders(string root)
    {
        _offlineFolder = Path.Combine(root, "Models", "SenseVoice");
        _providerStore = new(Path.Combine(root, "providers.dat"));
        _usageStore = new(Path.Combine(root, "meter-" + Month + ".dat"));
        try { _providers = _providerStore.Read() ?? new(); }
        catch (Exception ex) when (ConnectionStore.StorageError(ex)) { Notify("豆包配置无法读取，请重新设置。"); }
        try { _usage = _usageStore.Read() ?? new(Month); }
        catch (Exception ex) when (ConnectionStore.StorageError(ex)) { Notify("用量无法读取。"); }
        try
        {
            _space.Plan.UsageReceived += (client, tokens, left) => Track(u =>
            {
                _directQuota = left is { } remaining ? (client, remaining, DateTime.Now) : null;
                return u with { Calls = u.Calls + 1, Tokens = u.Tokens + tokens };
            });
        }
        catch (Exception ex) when (ConnectionStore.StorageError(ex)) { Notify("ChatGPT 账户不可用。"); }
        if (_useDevice) ApplyProviders();
        else _providers = new();
        InitSync(root);
    }

    private void ApplyProviders()
    {
        if (_providers.Offline)
        {
            if (_speech is not OfflineSpeech)
                _speech = OfflineSpeech.Installed(_offlineFolder) ? new OfflineSpeech(_offlineFolder) : null;
        }
        else
        {
            if (_speech is OfflineSpeech offline) { offline.Dispose(); _speech = _connection?.CreateSpeech(); }
            if (_providers.Speech.Length != 0 && !_providers.PreferQwen)
                _speech = new DoubaoSpeech(_providers.Speech, RecordSpeech);
            else if (_speech is DoubaoSpeech) _speech = _connection?.CreateSpeech();
        }
        // Isolate memories and usage between online accounts.
        _seedEditor = _providers.PreferDeepSeek && !_providers.LocalOnly && _providers.DeepSeekKey.Length > 0
            ? new PersonalAI(new DeepSeekEditor(_providers.DeepSeekKey,
                (i, o) => Track(u => u with { DeepTokens = u.DeepTokens + i + o })), new MemoryBook([], _ => { }))
            : !_providers.PreferGpt && !_providers.LocalOnly && _providers.Ark.Length > 0
            ? new PersonalAI(new DoubaoEditor(_providers.Ark, _providers.Model,
                (i, o) => Track(u => u with { Input = u.Input + i, Output = u.Output + o })), new MemoryBook([], _ => { }))
            : null;
    }

    internal void RecordSpeech(long ms) => Track(u => u with { Ms = u.Ms + ms });

    private void Track(Func<Usage, Usage> update)
    {
        if (!Dispatcher.CheckAccess()) { Dispatcher.InvokeAsync(() => Track(update)); return; }
        if (_usage.Month != Month)
        {
            _usageStore = new(Path.Combine(Path.GetDirectoryName(_profilePath)!, "meter-" + Month + ".dat"));
            _usage = new(Month);
        }
        _usage = update(_usage);
        try { _usageStore?.Save(_usage); }
        catch (Exception ex) when (ConnectionStore.StorageError(ex)) { Notify("用量仅本次有效，未写入磁盘。"); }
        RefreshPool();
    }

    private bool SaveProviders(Providers next)
    {
        try { _providerStore!.Save(next); }
        catch (Exception ex) when (ConnectionStore.StorageError(ex)) { Notify("未能保存模型配置"); return false; }
        _providers = next;
        ApplyProviders();
        if (_speech == null) { _control.Dispose(); ReleasePrepared(); _tray?.Dispose(); _tray = null; }
        Idle();
        return true;
    }

    private void ProviderClick(object sender, RoutedEventArgs e)
    {
        if (Busy || sender is not Button { Tag: string tag }) return;
        bool editing = EditPool.IsVisible || sender == ModelsShortcut && RailEdit.IsChecked == true;
        SetPool(false, false);
        switch (tag)
        {
            case "Seed" when _providers.Speech.Length > 0: SaveProviders(_providers with { PreferQwen = false, Offline = false }); break;
            case "Qwen" when _connection != null: SaveProviders(_providers with { PreferQwen = true, Offline = false }); break;
            case "Ark" when _providers.Ark.Length > 0: SaveProviders(_providers with { PreferGpt = false, PreferDeepSeek = false, LocalOnly = false }); break;
            case "GPT" when _ai != null: SaveProviders(_providers with { PreferGpt = true, PreferDeepSeek = false, LocalOnly = false }); break;
            case "Offline" when OfflineSpeech.Installed(_offlineFolder): SaveProviders(_providers with { Offline = true }); break;
            case "Offline": OpenSettings("Offline"); break;
            case "Deep" when _providers.DeepSeekKey.Length > 0:
                SaveProviders(_providers with { PreferDeepSeek = true, LocalOnly = false }); break;
            case "Deep": OpenSettings("Deep"); break;
            case "PauseEdit": SaveProviders(_providers with { LocalOnly = true }); break;
            case "Qwen": ShowSetup(); break;
            case "GPT": OpenSettings("Plan"); break;
            case "Ark": OpenSettings("Ark"); break;
            case "Model": OpenSettings(editing ? "Editing" : "Recognition"); break;
            case "Stats": SelectPage("Stats"); break;
            case "Usage": OpenSettings("Usage"); break;
            default: OpenSettings("Doubao"); break;
        }
    }

    private void PoolPage(object sender, RoutedEventArgs e)
    {
        if (!Busy) SetPool(sender == PoolAsr && !SpeechPool.IsVisible, sender == PoolText && !EditPool.IsVisible);
    }

    private void SetPool(bool speech, bool edit)
    {
        ModelCard.Visibility = speech || edit ? Visibility.Visible : Visibility.Collapsed;
        if (speech || edit)
        {
            ModelCard.Margin = new Thickness(0, 47, speech ? 150 + PoolText.ActualWidth + 18 : 150, 0);
            Reveal(ModelCard);
        }
        SpeechPool.Visibility = speech ? Visibility.Visible : Visibility.Collapsed;
        EditPool.Visibility = edit ? Visibility.Visible : Visibility.Collapsed;
        PoolAsrArrow.Data = Geometry.Parse(speech ? "M1,6 L5,2 9,6" : "M1,2 L5,6 9,2");
        PoolTextArrow.Data = Geometry.Parse(edit ? "M1,6 L5,2 9,6" : "M1,2 L5,6 9,2");
    }

    private void FillProviderFields()
    {
        ArkModel.Text = _providers.Model;
        SeedWarning.Visibility = Visibility.Collapsed;
        SeedTerms.IsChecked = _providers.SeedHotwords;
        SeedHint.Text = _providers.Speech.Length > 0 ? "已保存 · 留空沿用" : "豆包语音专用 API Key";
        ArkHint.Text = _providers.Ark.Length > 0 ? "已保存 · 留空沿用" : "方舟 API Key";
        ForgetProvider.Visibility = (ArkFields.Visibility == Visibility.Visible ? _providers.Ark : _providers.Speech).Length > 0
            ? Visibility.Visible : Visibility.Collapsed;
        RefreshPool();
    }

    private async void ConnectSeed(object sender, RoutedEventArgs e)
    {
        if (Busy) return;
        bool edit = ArkFields.IsVisible;
        string key = (edit ? ArkKey : SeedKey).Password.Trim();
        if (key.Length == 0) key = edit ? _providers.Ark : _providers.Speech;
        string model = ArkModel.Text.Trim();
        if (key.Length is < 1 or > 2048 || key.Any(c => c < 33 || c > 126) ||
            edit && (model.Length is < 1 or > 128 || model.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('-' or '.' or '_'))))
        { Notify(edit ? "请填写有效的方舟密钥和模型 ID" : "请填写有效的语音密钥"); return; }
        if (!edit)
        {
            using var check = _checking = new CancellationTokenSource();
            SeedSave.IsEnabled = SeedKey.IsEnabled = false;
            SeedSave.Content = "验证中…";
            SeedWarning.Visibility = Visibility.Collapsed;
            try
            {
                await _verifySeed(new DoubaoSpeech(key, _ => { }), check.Token);
                check.Token.ThrowIfCancellationRequested();
            }
            catch (OperationCanceledException) when (check.IsCancellationRequested) { return; }
            catch (Exception ex)
            {
                if (!check.IsCancellationRequested)
                {
                    SeedWarning.Text = ex is OnlineSpeechException ? ex.Message : "验证失败，请检查网络和语音密钥。";
                    SeedWarning.Visibility = Visibility.Visible;
                }
                return;
            }
            finally
            {
                _checking = null;
                SeedSave.Content = "保存并使用";
                SeedSave.IsEnabled = SeedKey.IsEnabled = true;
            }
        }
        if (!SaveProviders(edit
            ? _providers with { Ark = key, Model = model, PreferGpt = false, PreferDeepSeek = false, LocalOnly = false }
            : _providers with { Speech = key, SeedHotwords = SeedTerms.IsChecked == true, PreferQwen = false, Offline = false })) return;
        SeedKey.Clear(); ArkKey.Clear();
        FillProviderFields();
        Notify(edit ? "已保存，首次调用时验证授权" : "已连接豆包流式语音识别 2.0");
    }

    private void ForgetSeed(object sender, RoutedEventArgs e)
    {
        if (Busy || !SaveProviders(ArkFields.IsVisible
            ? _providers with { Ark = "", PreferGpt = true, LocalOnly = _providers.LocalOnly || _seedEditor != null && !_providers.PreferDeepSeek }
            : _providers with { Speech = "", PreferQwen = true, SeedHotwords = false })) return;
        SeedKey.Clear(); ArkKey.Clear();
        FillProviderFields();
        Notify("已清除豆包密钥");
    }

    private void OpenConsole(object sender, RoutedEventArgs e)
    {
        string url = (((Button)sender).Tag as string) switch
        {
            "Deep" => "https://platform.deepseek.com/api_keys",
            "Speech" => "https://console.volcengine.com/speech/new/setting/apikeys",
            "Ark" => "https://console.volcengine.com/ark/region:ark+cn-beijing/apiKey",
            _ => "https://console.volcengine.com/finance/bill/detail"
        };
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
        catch { Notify("请在浏览器中打开服务商控制台"); }
    }

    private void SyncDeliveryLabel()
    {
        DeliveryLabel.Text = _speech == null ? "等待连接" : !_prefs.InsertAtCursor ? "仅预览"
            : _speech is OfflineSpeech ? "逐句识别" : "实时输入";
        DeliveryLabel.ToolTip = _speech == null ? "在上方选择识别模型" :
            _prefs.InsertAtCursor ? "在支持光标校验的输入框中边说边写" : "结果只显示在 Keyless";
    }

    private void RefreshPool()
    {
        if (_providerStore == null) return;
        SeedState.IsChecked = _speech is DoubaoSpeech;
        QwenState.IsChecked = _speech is QwenRealtime;
        OfflineState.IsChecked = _speech is OfflineSpeech;
        OfflineActive.Visibility = _speech is OfflineSpeech ? Visibility.Visible : Visibility.Collapsed;
        OfflineUse.Visibility = OfflineSpeech.Installed(_offlineFolder) ? Visibility.Visible : Visibility.Collapsed;
        OfflineGet.Content = _download != null ? "取消下载" : OfflineUse.Visibility == Visibility.Visible ? "重新下载" : "下载模型";
        ArkState.IsChecked = _seedEditor != null && !_providers.PreferDeepSeek;
        GPTState.IsChecked = EditorAI != null && _seedEditor == null;
        UseGpt.Visibility = _ai != null && GPTState.IsChecked != true ? Visibility.Visible : Visibility.Collapsed;
        UseQwen.Visibility = _connection != null && QwenState.IsChecked != true ? Visibility.Visible : Visibility.Collapsed;
        DeepState.IsChecked = _seedEditor != null && _providers.PreferDeepSeek;
        DeepHint.Text = _providers.DeepSeekKey.Length > 0 ? "已保存 · 留空沿用" : "DeepSeek API Key";
        DeepForget.Visibility = _providers.DeepSeekKey.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        PauseEdit.Visibility = EditorAI == null ? Visibility.Collapsed : Visibility.Visible;
        PoolAsrIcon.Source = _speech is DoubaoSpeech ? AsrBrand.Source : QwenBrand.Source;
        PoolAsrIcon.Visibility = _speech is null or OfflineSpeech ? Visibility.Collapsed : Visibility.Visible;
        PoolAsrName.Text = _speech switch { DoubaoSpeech => "豆包", OfflineSpeech => "SenseVoice", null => "选择", _ => "千问" };
        if (GPTState.IsChecked == true) PoolTextIcon.SetResourceReference(Image.SourceProperty, "GptLogo");
        else PoolTextIcon.Source = _providers.PreferDeepSeek ? DeepBrand.Source : AsrBrand.Source;
        PoolTextIcon.Visibility = EditorAI == null ? Visibility.Collapsed : Visibility.Visible;
        LocalRuleIcon.Visibility = EditorAI == null ? Visibility.Visible : Visibility.Collapsed;
        PoolTextName.Text = EditorName;
        PoolAsr.ToolTip = _speech switch { DoubaoSpeech => "豆包 ASR 2.0", OfflineSpeech => "SenseVoice · 离线分句", null => "选择识别模型", _ => "千问 3.1 Flash" };
        PoolText.ToolTip = EditorAI == null ? "未启用在线整理" : EditorName;
        WordCount.Text = _prefs.Words.Length.ToString("N0");
        MemoryCount.Text = (_ai?.Memory.Notes.Length ?? 0).ToString("N0");
        var u = _usage.Month == Month ? _usage : new Usage(Month);
        RenderUsage();
        if (_directQuota is { } direct && _ai != null && _space.Plan.Profiles.Active?.ClientId == direct.Client)
        {
            DirectQuota.Text = $"Keyless · ChatGPT 返回的剩余额度  {direct.Percent:0.#}%  ·  {direct.Time:MM-dd HH:mm}";
            DirectQuota.Visibility = Visibility.Visible;
        }
        else DirectQuota.Visibility = Visibility.Collapsed;
        var account = _ai == null ? null : _space.Plan.Profiles.Active?.Email;
        KeylessIdentity.Text = _ai == null ? "未授权" : string.IsNullOrWhiteSpace(account) ? "浏览器已授权" : account;
        DeepUsage.Text = $"Keyless 本月用量   {u.DeepTokens:N0} tokens";
        GptUsage.Text = $"Keyless 本月调用 {u.Calls:N0} 次 · {u.Tokens:N0} tokens";
        SeedUsage.Text = $"Keyless 语音 {u.Ms / 60000d:0.##} 分钟 · 文字 {u.Input + u.Output:N0} tokens";
        AsrActive.Visibility = SeedState.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        QwenActive.Visibility = QwenState.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        ArkActive.Visibility = ArkState.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        PlanActive.Visibility = GPTState.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        DeepActive.Visibility = DeepState.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        DateOnly today = DateOnly.FromDateTime(DateTime.Now);
        var stats = _statistics.Load(today);
        var todayStats = stats?[today] ?? default;
        DrawActivity(stats, today);
        DailyCount.Text = !_prefs.CollectStats ? "统计已关闭" : stats == null ? "统计暂不可用" : $"今日  {todayStats.Characters:N0} 字";
        var elapsed = TimeSpan.FromMilliseconds(todayStats.Milliseconds);
        DailyTime.Text = _prefs.CollectStats && stats != null ? $"{todayStats.Sessions:N0} 次   ·   " +
            (elapsed.TotalMinutes < 1 ? $"{elapsed.TotalSeconds:0} 秒" : $"{elapsed.TotalMinutes:0.#} 分钟") : "";
        if (!_prefs.CollectStats) { LastRun.Visibility = Visibility.Collapsed; LastRun.ToolTip = null; }
        SyncDeliveryLabel();
        int days = Heat.Columns;
        TotalWords.Text = stats == null ? "—" : stats.Total(days).Characters.ToString("N0");
        StatusLight.Fill = _speech == null ? Brushes.Silver : Brushes.SeaGreen;
        if (Heat.Children.Count == 0)
            for (int i = 0; i < days; i++) Heat.Children.Add(new Border { Margin = new Thickness(.8, 0, .8, 0), VerticalAlignment = VerticalAlignment.Bottom, CornerRadius = new CornerRadius(2) });
        double peak = Math.Max(1, Enumerable.Range(0, days).Max(i => stats?[today.AddDays(-i)].Characters ?? 0));
        for (int i = 0; i < days; i++)
        {
            var day = today.AddDays(i + 1 - days);
            var chars = stats?[day].Characters ?? 0;
            var cell = (Border)Heat.Children[i];
            cell.SetResourceReference(Border.BackgroundProperty, chars == 0 ? "WellBrush" : "MeterBrush");
            cell.Height = chars == 0 ? 3 : 4 + 24 * chars / peak;
            cell.Opacity = chars == 0 ? 1 : .48 + .52 * chars / peak;
            cell.ToolTip = $"{day:MM-dd} · {chars:N0} 字";
        }
    }
}
