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
    readonly ComboBox apps = new() { ItemsSource = Target.All, SelectedIndex = 0, Width = 161, Padding = new Thickness(5) };
    readonly ComboBox tests = new() { ItemsSource = Scenario.All, SelectedIndex = 0, Width = 145, Padding = new Thickness(5) };
    Scenario Plan => (Scenario)tests.SelectedItem;
    readonly TextBlock sample = Label("", 15, true);
    readonly TextBlock next = Label("", 15, true);
    readonly Button start = ActionButton("复制样本并开始");
    readonly Button cancel = ActionButton("停止");
    readonly Button copy = ActionButton("复制本次报告");
    readonly TextBlock status = Label("准备就绪", 15, true);
    readonly TextBlock report = Label("检查期间窗口置顶，按快捷键时请保持测试框获得焦点。", 13);
    readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromSeconds(150) };
    CancellationTokenSource? session;
    Probe? prior;
    bool busy;
    IntPtr handle;
    string log = "", shortcut = "";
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

    void Instructions(int step)
    {
        sample.Text = $"第 {step + 1} / {Plan.Words.Length} 步    " + (step == 0 ? "粘贴样本" : "只修改目标词");
        next.Text = Plan.Sample(step);
    }

    [STAThread]
    static int Main(string[] args)
    {
        if (args.Length == 2 && args[0] == "--browser-test" && (args[1] == "Edge" || args[1] == "Chrome") && Environment.GetEnvironmentVariable("GITHUB_ACTIONS") == "true")
            return Task.Run(() => BrowserChecks.Run(args[1])).GetAwaiter().GetResult();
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
        Title = "Keyless · 输入兼容性检查 0.1.2";
        Width = 478; Height = 649; MinWidth = 452; MinHeight = 380;
        FontFamily = new FontFamily("Microsoft YaHei UI"); FontSize = 14;
        Background = new SolidColorBrush(Color.FromRgb(246, 248, 251));
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        var root = new StackPanel { Margin = new Thickness(20) };
        Content = new ScrollViewer { Content = root, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        root.Children.Add(Label("Keyless   /   输入兼容性检查", 19, true));
        root.Children.Add(Label("仅测试空白草稿框，不要发送。开始会覆盖剪贴板。", 13));
        var options = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 14, 0, 10) };
        foreach (var item in new UIElement[] { Label("应用  ", 13), apps, Label("    样本  ", 13), tests })
            options.Children.Add(item);
        root.Children.Add(options);
        var controls = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(-7, 0, 0, 14) };
        foreach (var item in new Control[] { start, cancel, copy }) controls.Children.Add(item);
        root.Children.Add(controls);
        tests.SelectionChanged += (_, _) => Instructions(0);
        Instructions(0);
        root.Children.Add(sample);
        next.Foreground = new SolidColorBrush(Color.FromRgb(33, 81, 154));
        root.Children.Add(next);
        root.Children.Add(Label("每步都将光标移到末尾，再按本轮快捷键。不要发送。", 13));
        status.Foreground = new SolidColorBrush(Color.FromRgb(7, 107, 91));
        var box = new StackPanel { Children = { status, new ScrollViewer { Content = report,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto, MaxHeight = 208 } } };
        root.Children.Add(new Border { Child = box, Padding = new Thickness(14), Background = Brushes.White,
            CornerRadius = new CornerRadius(10), Margin = new Thickness(0, 14, 0, 10) });
        copy.HorizontalAlignment = HorizontalAlignment.Left;
        copy.Margin = new Thickness(0, 0, 0, 8);

        root.Children.Add(Label("每轮 150 秒，仅按快捷键时读取。报告不含实际输入框内容。可拖动本窗口以便观察。", 12));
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
        if (!Put(Plan.Sample(0)))
        {
            UnregisterHotKey(handle, 1);
            status.Text = "剪贴板忙，请重试"; return;
        }
        Instructions(0);
        shortcut = key;
        session = new CancellationTokenSource();
        log = $"Keyless InputCheck 0.1.2  /  {apps.SelectedItem}  /  {Plan.Name}  /  {key}";
        report.Text = "请切换到目标应用，粘贴样本后按快捷键。";
        status.Text = "已复制样本 · " + key;
        Topmost = cancel.IsEnabled = true;
        start.IsEnabled = copy.IsEnabled = apps.IsEnabled = tests.IsEnabled = false;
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

        Topmost = cancel.IsEnabled = false;
        apps.IsEnabled = tests.IsEnabled = true; start.IsEnabled = !busy;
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
        var target = (Target)apps.SelectedItem;
        var plan = Plan;
        var first = prior;
        var current = session!;
        var token = current.Token;
        busy = true;
        status.Text = "正在检查…";
        var task = Task.Run(() => Probe.Read(target, plan, hwnd, first, token));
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
        log += $"\n\n第 {p.Step + 1} 步 · {p.Result}\n{p.Details}";
        report.Text = p.Details.TrimStart();
        if (!p.Matched || p.Step + 1 == plan.Words.Length) Stop(p.Result);
        else
        {
            prior = p;
            Instructions(p.Step + 1);
            status.Text = "请修改为上方蓝色样本，再按 " + shortcut;
        }
    }
}
