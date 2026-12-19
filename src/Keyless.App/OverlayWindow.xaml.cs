using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Keyless.App.Native;

namespace Keyless.App;

public partial class OverlayWindow : Window
{
    private readonly DispatcherTimer _hide = new();
    private Storyboard? _pulse;
    private string? _displayedTime;
    public event Action? Finish;
    public event Action? Cancel;
    public event Action? Open;
    public event Action? Copy;
    private Func<Task>? _paste;

    public OverlayWindow()
    {
        InitializeComponent();
        _pulse = TryFindResource("ProcessingPulse") as Storyboard;
        _hide.Tick += (_, _) => Dismiss();
        SourceInitialized += (_, _) =>
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            const int exStyle = -20;
            const int noActivate = 0x08000000, toolWindow = 0x80;
            SetWindowLongPtr(hwnd, exStyle, GetWindowLongPtr(hwnd, exStyle) | noActivate | toolWindow);
        };
    }

    public void Begin(string label = "")
    {
        OnlineLabel.Text = label;
        OnlineLabel.Visibility = label.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        _paste = null;
        CopyStrip.Visibility = Visibility.Collapsed;
        _hide.Stop();
        StopPulse();
        Meter.Reset();
        FinishButton.IsEnabled = true;
        FinishButton.Visibility = Visibility.Visible;
        ProcessingStrip.Visibility = Visibility.Collapsed;
        DoneStrip.Visibility = Visibility.Collapsed;
        Notice.Visibility = Visibility.Collapsed;
        Present();
    }

    public void UpdateLevel(float value, string time)
    {
        Meter.Push(value);
        if (time == _displayedTime) return;
        _displayedTime = time;
        FinishButton.ToolTip = $"{time} · 点击结束听写 · 右键或 Esc 取消";
    }

    public void ShowProcessing()
    {
        _paste = null;
        CopyStrip.Visibility = Visibility.Collapsed;
        _hide.Stop();
        FinishButton.Visibility = Visibility.Collapsed;
        DoneStrip.Visibility = Visibility.Collapsed;
        Notice.Visibility = Visibility.Collapsed;
        ProcessingStrip.Visibility = Visibility.Visible;
        _pulse?.Begin(this, true);
        if (!IsVisible) Present();
    }

    public void ShowDone(string label = "已输入", int milliseconds = 900)
    {
        _paste = null;
        CopyStrip.Visibility = Visibility.Collapsed;
        _hide.Stop();
        StopPulse();
        DoneText.Text = label;
        FinishButton.Visibility = Visibility.Collapsed;
        ProcessingStrip.Visibility = Visibility.Collapsed;
        Notice.Visibility = Visibility.Collapsed;
        DoneStrip.Visibility = Visibility.Visible;
        if (!IsVisible) Present();
        if (milliseconds <= 0) return;
        _hide.Interval = TimeSpan.FromMilliseconds(milliseconds);
        _hide.Start();
    }

    public void ShowNotice(string message, int milliseconds = 2000)
    {
        if (milliseconds == 0 && (message == "正在识别…" || message == "正在取消…"))
        {
            ShowProcessing();
            return;
        }
        if (message == "已输入")
        {
            ShowDone(message, milliseconds);
            return;
        }
        _paste = null;
        CopyStrip.Visibility = Visibility.Collapsed;
        _hide.Stop();
        StopPulse();
        NoticeText.Text = message;
        FinishButton.Visibility = Visibility.Collapsed;
        ProcessingStrip.Visibility = Visibility.Collapsed;
        DoneStrip.Visibility = Visibility.Collapsed;
        Notice.Visibility = Visibility.Visible;
        if (!IsVisible) Present();
        if (milliseconds <= 0) return;
        _hide.Interval = TimeSpan.FromMilliseconds(milliseconds);
        _hide.Start();
    }

    public void OfferCopy(string reason, Func<Task>? paste = null)
    {
        ShowNotice(reason, paste == null ? 6200 : 10000);
        Notice.Visibility = Visibility.Collapsed;
        CopyReason.Text = paste == null ? reason + " · 查看" : "查看";
        _paste = paste;
        PasteButton.Visibility = paste == null ? Visibility.Collapsed : Visibility.Visible;
        CopyStrip.Visibility = Visibility.Visible;
    }

    private async void PasteClick(object sender, RoutedEventArgs e)
    {
        var paste = _paste;
        Dismiss();
        if (paste != null) await paste();
    }

    private void CopyClick(object sender, RoutedEventArgs e) => Copy?.Invoke();

    public void Dismiss()
    {
        _paste = null;
        CopyStrip.Visibility = Visibility.Collapsed;
        _hide.Stop();
        StopPulse();
        Hide();
    }

    private void StopPulse() => _pulse?.Stop(this);

    private void Present()
    {
        var monitor = MonitorFromWindow(InputTarget.GetForegroundWindow(), 2); // nearest display
        var info = new MonitorInfo { Size = (uint)Marshal.SizeOf<MonitorInfo>() };
        if (!GetMonitorInfo(monitor, ref info))
        {
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            Show();
            return;
        }
        var area = info.Work;
        var window = new WindowInteropHelper(this).EnsureHandle();
        // Monitor work areas are physical pixels. Position twice to account for per-monitor DPI changes.
        Position();
        Show();
        Position();

        void Position()
        {
            var scale = Math.Max(1, GetDpiForWindow(window) / 96d);
            var x = area.Left + (area.Right - area.Left - Width * scale) / 2;
            var y = area.Bottom - (Height + 22) * scale;
            SetWindowPos(window, -1, (int)x, (int)y, 0, 0, 0x0001 | 0x0010);
        }
    }

    private void FinishClick(object sender, RoutedEventArgs e) => Finish?.Invoke();
    private void DismissRightClick(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        Cancel?.Invoke();
    }
    private void OpenClick(object sender, RoutedEventArgs e) => Open?.Invoke();

    [StructLayout(LayoutKind.Sequential)]
    private struct ScreenRect { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo { public uint Size; public ScreenRect Monitor, Work; public uint Flags; }

    [DllImport("user32.dll")]
    private static extern nint MonitorFromWindow(nint window, uint flags);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool GetMonitorInfo(nint monitor, ref MonitorInfo info);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern nint GetWindowLongPtr(nint window, int index);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    private static extern nint SetWindowLongPtr(nint window, int index, nint value);
    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(nint window);
    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(nint window, nint insertAfter, int x, int y, int w, int h, uint flags);
}
