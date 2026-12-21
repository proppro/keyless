using System;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace Keyless.InputCheck;

internal sealed class Program : Window
{
    [DllImport("user32.dll")] static extern bool RegisterHotKey(IntPtr w, int id, uint modifiers, uint key);
    [DllImport("user32.dll")] static extern bool UnregisterHotKey(IntPtr w, int id);
    readonly ComboBox apps = new() { ItemsSource = Probe.Apps, SelectedIndex = 0, Width = 105 };
    readonly Button start = ActionButton("复制样本并开始");
    readonly Button cancel = ActionButton("停止");
    readonly Button copy = ActionButton("复制本次报告");
    readonly TextBlock status = Label("准备就绪", 15, true);
    readonly TextBlock report = Label("检查期间窗口置顶，按快捷键时请保持测试框获得焦点。", 13);
    readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromSeconds(90) };
    CancellationTokenSource? session;
    Probe? prior;
    bool busy;
    IntPtr handle;
    string log = "";
    readonly TextBlock firstHint = Label("", 14);
    readonly TextBlock secondHint = Label("", 14);

    internal static string? PickShortcut(Func<uint, uint, bool> register)
    {
        const uint ctrl = 2, alt = 1, shift = 4, noRepeat = 0x4000;
        foreach (uint modifier in new[] { alt, shift })
        {
            for (uint fn = 9; fn <= 11; fn++)
            {
                // VK_F1 is 0x70. F12 is reserved for debuggers.
                if (register(noRepeat | ctrl | modifier, 0x70 + fn - 1))
                    return "Ctrl + " + (modifier == alt ? "Alt" : "Shift") + " + F" + fn;
            }
        }
        return null;
    }

    void ShowShortcut(string key)
    {
        firstHint.Text = "      保持光标在末尾，按 " + key + "。";
        secondHint.Text = "      光标移到末尾，再按一次 " + key + "。";
    }

    [STAThread]
    static int Main(string[] args)
    {
        var app = new Application();
        if (args.Length == 1 && args[0] == "--self-test") return Checks.Run(app);
        return app.Run(new Program());
    }

    static TextBlock Label(string text, int size, bool bold = false) => new()
    {
        Text = text, FontSize = size, FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal,
        TextWrapping = TextWrapping.Wrap, Foreground = new SolidColorBrush(Color.FromRgb(29, 48, 67)),
        LineHeight = size + 8
    };
    static Button ActionButton(string text) => new()
    {
        Content = text, Padding = new Thickness(12, 7, 12, 7), Background = Brushes.White,
        BorderBrush = Brushes.LightGray, Margin = new Thickness(7, 0, 0, 0)
    };
    internal Program()
    {
        Title = "Keyless · 输入兼容性检查";
        Width = 454; Height = 608; MinWidth = 425; MinHeight = 380;
        FontFamily = new FontFamily("Microsoft YaHei UI"); FontSize = 14;
        Background = new SolidColorBrush(Color.FromRgb(246, 248, 251));
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        var root = new StackPanel { Margin = new Thickness(20) };
        Content = new ScrollViewer { Content = root, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        root.Children.Add(Label("Keyless   /   输入兼容性检查", 19, true));
        root.Children.Add(Label("仅测试空白草稿框，不要发送。开始会覆盖剪贴板。", 13));
        var controls = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 16, 0, 16) };
        foreach (var item in new Control[] { apps, start, cancel }) controls.Children.Add(item);
        root.Children.Add(controls);
        root.Children.Add(Label("1   在所选应用空白框粘贴   A[key less]B", 14, true));
        ShowShortcut("本轮快捷键");
        root.Children.Add(firstHint);
        root.Children.Add(Label("2   只改括号内的词，得到   A[Keyless]B", 14, true));
        root.Children.Add(secondHint);
        status.Foreground = new SolidColorBrush(Color.FromRgb(7, 107, 91));
        var box = new StackPanel { Children = { status, report } };
        root.Children.Add(new Border { Child = box, Padding = new Thickness(14), Background = Brushes.White,
            CornerRadius = new CornerRadius(10), Margin = new Thickness(0, 14, 0, 10) });
        copy.HorizontalAlignment = HorizontalAlignment.Left;
        copy.Margin = new Thickness(0, 0, 0, 8);
        root.Children.Add(copy);
        root.Children.Add(Label("每轮 90 秒，仅按快捷键时读取。报告不含实际输入框内容。可拖动本窗口以便观察。", 12));
        copy.IsEnabled = cancel.IsEnabled = false;
        start.Click += (_, _) => Start();
        cancel.Click += (_, _) => Stop("已停止");
        copy.Click += (_, _) => status.Text = Put(log) ? "报告已复制" : "剪贴板忙，请重试";
        timer.Tick += (_, _) => Stop("已超时，请重新开始");
        SourceInitialized += (_, _) =>
        {
            handle = new WindowInteropHelper(this).Handle;
            HwndSource.FromHwnd(handle).AddHook(Message);
        };
        Closed += (_, _) => Stop("已退出");
    }

    static bool Put(string s)
    {
        try { Clipboard.SetText(s); return true; }
        catch { return false; }
    }

    void Start()
    {
        if (session != null || busy) return;
        var key = PickShortcut((mods, vk) => RegisterHotKey(handle, 1, mods, vk));
        if (key == null)
        {
            status.Text = "六组快捷键均不可用，请关闭冲突程序再试";
            report.Text = "已尝试 Ctrl + Alt 或 Ctrl + Shift 搭配 F9、F10、F11。";
            return;
        }
        if (!Put(Probe.Before))
        {
            UnregisterHotKey(handle, 1);
            status.Text = "剪贴板忙，请重试"; return;
        }
        ShowShortcut(key);
        session = new CancellationTokenSource();
        log = $"Keyless InputCheck 0.1.1  /  {apps.SelectedItem}  /  {key}";
        report.Text = "请切换到目标应用，粘贴样本后按快捷键。";
        status.Text = "已复制样本 · " + key;
        Topmost = cancel.IsEnabled = true;
        start.IsEnabled = copy.IsEnabled = apps.IsEnabled = false;
        timer.Start();
    }

    void Stop(string message)
    {
        timer.Stop();
        if (session == null) return;
        UnregisterHotKey(handle, 1);
        session.Cancel(); session.Dispose(); session = null;
        prior = null;
        if (!IsVisible) return;
        ShowShortcut("本轮快捷键");
        Topmost = cancel.IsEnabled = false;
        apps.IsEnabled = true; start.IsEnabled = !busy;
        copy.IsEnabled = true;
        status.Text = message;
        log += "\n" + message;
    }

    IntPtr Message(IntPtr hwnd, int msg, IntPtr key, IntPtr data, ref bool handled)
    {
        if (msg == 0x0312 && key.ToInt32() == 1 && session != null)
        {
            handled = true;
            if (!busy) _ = CheckAsync();
        }
        return IntPtr.Zero;
    }

    async Task CheckAsync()
    {
        var hwnd = Probe.GetForegroundWindow();
        int index = apps.SelectedIndex;
        var first = prior;
        var current = session!;
        var token = current.Token;
        busy = true;
        status.Text = "正在检查…";
        var task = Task.Run(() => Probe.Read(index, hwnd, first, token));
        var done = await Task.WhenAny(task, Task.Delay(5000, token));
        if (done != task)
        {
            if (session == current) Stop("控件响应超时，请重启检查工具");
            // Keep at most one blocked UIA worker, even when a provider hangs.
            await task;
        }
        busy = false;
        if (session != current) { if (IsVisible) start.IsEnabled = true; return; }
        var p = await task;
        log += "\n\n" + (first == null ? "第一次" : "第二次") + " · " + p.Result + "\n" + p.Details;
        report.Text = first == null ? p.Details : first.Details + "\n\n" + p.Details;
        if (!p.Matched || first != null) Stop(p.Result);
        else
        {
            prior = p;
            status.Text = "已读取 · 请改成 A[Keyless]B 后再按快捷键";
        }
    }
}
