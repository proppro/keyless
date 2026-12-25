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
        bool PreferQwen = false, bool PreferGpt = false, bool LocalOnly = false);
    private sealed record Usage(string Month, long Ms = 0, long Input = 0, long Output = 0, long Calls = 0,
        long Tokens = 0);
    private static string Month => DateTime.Now.ToString("yyyy-MM", CultureInfo.InvariantCulture);
    private (string Client, double Percent, DateTime Time)? _directQuota;
    private Providers _providers = new();
    private Usage _usage = new(Month);
    private ProtectedStore<Providers>? _providerStore;
    private ProtectedStore<Usage>? _usageStore;
    private PersonalAI? _seedEditor;
    private PersonalAI? EditorAI => _providers.LocalOnly ? null : _seedEditor ?? _ai;
    private string EditFailure(Exception ex) => _seedEditor == null ? PlanException.Explain(ex) :
        ex is PlanException p ? p.Message : "豆包整理未完成，请检查方舟密钥和网络。";

    private void InitProviders(string root)
    {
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
        if (_providers.Speech.Length != 0 && !_providers.PreferQwen)
            _speech = new DoubaoSpeech(_providers.Speech, RecordSpeech);
        else if (_speech is DoubaoSpeech) _speech = _connection?.CreateSpeech();
        // Do not share a ChatGPT account's private memories with Ark.
        _seedEditor = !_providers.PreferGpt && !_providers.LocalOnly && _providers.Ark.Length > 0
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
        bool editing = EditPool.IsVisible;
        SetPool(false, false);
        switch (tag)
        {
            case "Seed" when _providers.Speech.Length > 0: SaveProviders(_providers with { PreferQwen = false }); break;
            case "Qwen" when _connection != null: SaveProviders(_providers with { PreferQwen = true }); break;
            case "Ark" when _providers.Ark.Length > 0: SaveProviders(_providers with { PreferGpt = false, LocalOnly = false }); break;
            case "GPT" when _ai != null: SaveProviders(_providers with { PreferGpt = true, LocalOnly = false }); break;
            case "Local": SaveProviders(_providers with { LocalOnly = true }); break;
            case "Qwen": ShowSetup(); break;
            case "GPT": OpenSettings("Plan"); break;
            case "Ark": OpenSettings("Ark"); break;
            case "Model": OpenSettings(editing ? "Editing" : "Recognition"); break;
            case "Stats": SelectPage("Stats"); break;
            case "Usage": OpenSettings("Usage"); break;
            default: OpenSettings("Doubao"); break;
        }
    }

    private void PoolPage(object sender, RoutedEventArgs e) =>
        SetPool(sender == PoolAsr && !SpeechPool.IsVisible, sender == PoolText && !EditPool.IsVisible);

    private void SetPool(bool speech, bool edit)
    {
        SpeechPool.Visibility = speech ? Visibility.Visible : Visibility.Collapsed;
        EditPool.Visibility = edit ? Visibility.Visible : Visibility.Collapsed;
        PoolAsrArrow.Data = Geometry.Parse(speech ? "M1,6 L5,2 9,6" : "M1,2 L5,6 9,2");
        PoolTextArrow.Data = Geometry.Parse(edit ? "M1,6 L5,2 9,6" : "M1,2 L5,6 9,2");
    }

    private void FillProviderFields()
    {
        ArkModel.Text = _providers.Model;
        SeedWarning.Visibility = Visibility.Collapsed;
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
            ? _providers with { Ark = key, Model = model, PreferGpt = false, LocalOnly = false }
            : _providers with { Speech = key, PreferQwen = false })) return;
        SeedKey.Clear(); ArkKey.Clear();
        FillProviderFields();
        Notify(edit ? "已保存，首次调用时验证授权" : "已连接豆包流式语音识别 2.0");
    }

    private void ForgetSeed(object sender, RoutedEventArgs e)
    {
        if (Busy || !SaveProviders(ArkFields.IsVisible
            ? _providers with { Ark = "", PreferGpt = true, LocalOnly = _providers.LocalOnly || _seedEditor != null }
            : _providers with { Speech = "", PreferQwen = true })) return;
        SeedKey.Clear(); ArkKey.Clear();
        FillProviderFields();
        Notify("已清除豆包密钥");
    }

    private void OpenConsole(object sender, RoutedEventArgs e)
    {
        string url = (((Button)sender).Tag as string) switch
        {
            "Speech" => "https://console.volcengine.com/speech/new/setting/apikeys",
            "Ark" => "https://console.volcengine.com/ark/region:ark+cn-beijing/apiKey",
            _ => "https://console.volcengine.com/finance/bill/detail"
        };
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
        catch { Notify("请在浏览器中打开火山引擎控制台"); }
    }

    private void RefreshPool()
    {
        if (_providerStore == null) return;
        SeedState.IsChecked = _speech is DoubaoSpeech;
        QwenState.IsChecked = _speech is QwenRealtime;
        ArkState.IsChecked = _seedEditor != null;
        GPTState.IsChecked = EditorAI != null && _seedEditor == null;
        LocalState.IsChecked = EditorAI == null;
        PoolAsrIcon.Source = _speech is DoubaoSpeech ? AsrBrand.Source : QwenBrand.Source;
        PoolAsrIcon.Visibility = _speech == null ? Visibility.Collapsed : Visibility.Visible;
        PoolAsrName.Text = _speech switch { DoubaoSpeech => "豆包", null => "选择", _ => "千问" };
        if (GPTState.IsChecked == true) PoolTextIcon.SetResourceReference(Image.SourceProperty, "GptLogo");
        else PoolTextIcon.Source = AsrBrand.Source;
        PoolTextIcon.Visibility = EditorAI == null ? Visibility.Collapsed : Visibility.Visible;
        LocalRuleIcon.Visibility = EditorAI == null ? Visibility.Visible : Visibility.Collapsed;
        PoolTextName.Text = _seedEditor != null ? "豆包" : EditorAI == null ? "本地" : "ChatGPT";
        PoolAsr.ToolTip = _speech switch { DoubaoSpeech => "豆包 ASR 2.0", null => "选择识别模型", _ => "千问 3.1 Flash" };
        PoolText.ToolTip = _seedEditor != null ? "豆包 Seed" : EditorAI == null ? "本地规则" : "ChatGPT";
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
        GptUsage.Text = $"Keyless 本月调用 {u.Calls:N0} 次 · {u.Tokens:N0} tokens";
        SeedUsage.Text = $"Keyless 语音 {u.Ms / 60000d:0.##} 分钟 · 文字 {u.Input + u.Output:N0} tokens";
        AsrActive.Visibility = SeedState.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        QwenActive.Visibility = QwenState.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        ArkActive.Visibility = ArkState.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        PlanActive.Visibility = GPTState.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        RulesActive.Visibility = LocalState.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        DateOnly today = DateOnly.FromDateTime(DateTime.Now);
        var stats = _statistics.Load(today);
        TotalWords.Text = stats == null ? "—" : stats.Total(32).Characters.ToString("N0");
        StatusLight.Fill = _speech == null ? Brushes.Silver : Brushes.SeaGreen;
        if (Heat.Children.Count == 0)
            for (int i = 0; i < 32; i++) Heat.Children.Add(new Border { Margin = new Thickness(1.3), CornerRadius = new CornerRadius(2.5) });
        for (int i = 0; i < 32; i++)
        {
            var day = today.AddDays(i - 31);
            var chars = stats?[day].Characters ?? 0;
            var cell = (Border)Heat.Children[i];
            cell.SetResourceReference(Border.BackgroundProperty, chars == 0 ? "WellBrush" : "MeterBrush");
            cell.Opacity = chars == 0 ? 1 : Math.Clamp(.28 + chars / 1200d, .28, 1);
            cell.ToolTip = $"{day:MM-dd} · {chars:N0} 字";
        }
    }
}
