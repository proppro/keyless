using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Keyless.App.Native;
using Keyless.Core;

namespace Keyless.App;

public partial class OverlayWindow : Window
{
    private readonly DispatcherTimer _hide = new();
    private readonly DispatcherTimer _demo = new() { Interval = TimeSpan.FromMilliseconds(38) };
    private Storyboard? _pulse;
    private string? _displayedTime;
    private CapsuleStyle _style = CapsuleStyle.Porcelain01;
    private CapsuleColor _tone = CapsuleColor.White;
    private int _demoTick;
    private nint _targetWindow;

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
        _demo.Tick += DemoTick;
        ApplyAppearance(_style, _tone);
        SourceInitialized += (_, _) =>
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            const int exStyle = -20;
            const int noActivate = 0x08000000, toolWindow = 0x80;
            SetWindowLongPtr(hwnd, exStyle, GetWindowLongPtr(hwnd, exStyle) | noActivate | toolWindow);
        };
    }

    public void ApplyAppearance(CapsuleStyle style, CapsuleColor tone)
    {
        _style = style;
        _tone = tone;
        bool white = tone == CapsuleColor.White;
        bool frosted = style == CapsuleStyle.Frosted06;
        bool slim = style == CapsuleStyle.Slim08;

        bool companion = style == CapsuleStyle.Companion;
        Friend.Visibility = companion ? Visibility.Visible : Visibility.Collapsed;
        LiveDot.Visibility = companion ? Visibility.Collapsed : Visibility.Visible;
        double h = companion ? 50 : slim ? 28 : 38;
        Capsule.Height = h;
        Capsule.CornerRadius = new CornerRadius(h / 2);
        InnerRim.CornerRadius = new CornerRadius(Math.Max(4, h / 2 - 1));
        FinishButton.Height = h - 2;
        Notice.Height = h - 2;
        LiveDot.Width = LiveDot.Height = slim ? 6.5 : 7.5;
        Meter.Width = companion ? 96 : style == CapsuleStyle.Ribbon02 ? 96 : slim ? 88 : 84;
        Meter.Height = companion ? 28 : slim ? 14 : 18;

        Color bg = (white, frosted) switch
        {
            (true, false) => Color.FromRgb(255, 255, 255),
            (true, true) => Color.FromArgb(222, 255, 255, 255),
            (false, false) => Color.FromRgb(19, 20, 24),
            (false, true) => Color.FromArgb(208, 19, 20, 24)
        };
        Color border = (white, frosted) switch
        {
            (true, false) => Color.FromRgb(226, 226, 220),
            (true, true) => Color.FromArgb(72, 20, 21, 25),
            (false, false) => Color.FromRgb(44, 46, 55),
            (false, true) => Color.FromArgb(64, 255, 255, 255)
        };
        Color inner = white
            ? Color.FromArgb(frosted ? (byte)235 : (byte)200, 255, 255, 255)
            : Color.FromArgb(frosted ? (byte)42 : (byte)22, 255, 255, 255);
        Color ink = white ? Color.FromRgb(20, 21, 25) : Color.FromRgb(245, 246, 250);
        Color muted = white ? Color.FromRgb(116, 118, 126) : Color.FromRgb(152, 156, 168);
        Color rec = white ? Color.FromRgb(229, 69, 51) : Color.FromRgb(242, 85, 68);
        Color ok = white ? Color.FromRgb(16, 185, 129) : Color.FromRgb(52, 211, 153);

        Capsule.Background = new SolidColorBrush(bg);
        Capsule.BorderBrush = new SolidColorBrush(border);
        InnerRim.BorderBrush = new SolidColorBrush(inner);
        CapsuleShadow.Color = white ? Color.FromRgb(18, 18, 16) : Colors.Black;
        CapsuleShadow.Opacity = white ? 0.18 : 0.48;

        var inkBrush = new SolidColorBrush(ink);
        var mutedBrush = new SolidColorBrush(muted);
        LiveDot.Fill = new SolidColorBrush(rec);
        OnlineLabel.Foreground = inkBrush;
        OnlineBadge.Background = new SolidColorBrush(white ? Color.FromArgb(18, 18, 18, 16) : Color.FromArgb(28, 255, 255, 255));
        Dot1.Fill = Dot2.Fill = Dot3.Fill = inkBrush;
        DoneCheck.Stroke = new SolidColorBrush(ok);
        DoneText.Foreground = inkBrush;
        NoticeText.Foreground = inkBrush;
        OpenCopyBtn.Foreground = mutedBrush;
        CopyOnlyBtn.Foreground = inkBrush;
        CopySep.Background = new SolidColorBrush(white ? Color.FromArgb(40, 18, 18, 16) : Color.FromArgb(46, 255, 255, 255));
        PasteButton.Background = inkBrush;
        PasteButton.Foreground = new SolidColorBrush(white ? Colors.White : Color.FromRgb(19, 20, 24));

        Meter.Configure(style, tone);
    }

    public void PreviewDemo(CapsuleStyle style, CapsuleColor tone)
    {
        ApplyAppearance(style, tone);
        _demoTick = 0;
        Begin();
        _demo.Start();
    }

    private void DemoTick(object? sender, EventArgs e)
    {
        _demoTick++;
        // First 1.2s silent (shows dots for 01/02 or line for 06/08), then 2.2s animated speech wave, then dismiss
        if (_demoTick < 26)
        {
            Meter.Push(0f);
        }
        else if (_demoTick < 86)
        {
            double t = (_demoTick - 26) * 0.18;
            float env = (float)(0.25 + 0.72 * Math.Abs(Math.Sin(t * 0.85) * Math.Cos(t * 0.35)));
            Meter.Push(env);
        }
        else
        {
            _demo.Stop();
            ShowDone("预览完成", 800);
        }
    }

    public void Begin(string label = "", nint targetWindow = 0)
    {
        _demo.Stop();
        _targetWindow = targetWindow;
        SetReady(label);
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

    public void SetReady(string label)
    {
        OnlineLabel.Text = label;
        OnlineBadge.Visibility = label.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        LiveDot.Opacity = 1;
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
        _demo.Stop();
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
        _demo.Stop();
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
        _demo.Stop();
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
        _demo.Stop();
        _paste = null;
        CopyStrip.Visibility = Visibility.Collapsed;
        _hide.Stop();
        StopPulse();
        Hide();
    }

    private void StopPulse() => _pulse?.Stop(this);

    internal static ScreenRect? WorkArea(nint anchor)
    {
        var monitor = MonitorFromWindow(anchor, 2);
        var info = new MonitorInfo { Size = (uint)Marshal.SizeOf<MonitorInfo>() };
        return GetMonitorInfo(monitor, ref info) ? info.Work : null;
    }

    private void Present()
    {
        var anchor = _targetWindow != 0 ? _targetWindow : InputTarget.GetForegroundWindow();
        if (WorkArea(anchor) is not { } area)
        {
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            if (!IsVisible) Show();
            return;
        }
        var window = new WindowInteropHelper(this).EnsureHandle();
        Position();
        if (!IsVisible) Show();
        Position();

        void Position()
        {
            var scale = Math.Max(1, GetDpiForWindow(window) / 96d);
            double wPx = Width * scale;
            double hPx = Height * scale;
            // Always center horizontally in the lower half of the entire active screen
            double x = area.Left + (area.Right - area.Left - wPx) / 2;
            double y = area.Bottom - hPx - 36 * scale;

            double padX = 8 * scale;
            double padY = 12 * scale;
            x = Math.Clamp(x, area.Left + padX, Math.Max(area.Left + padX, area.Right - wPx - padX));
            y = Math.Clamp(y, area.Top + padY, Math.Max(area.Top + padY, area.Bottom - hPx - padY));

            const uint swpNoSize = 0x0001, swpNoActivate = 0x0010, swpNoOwnerZOrder = 0x0200;
            SetWindowPos(window, -1, (int)Math.Round(x), (int)Math.Round(y), 0, 0, swpNoSize | swpNoActivate | swpNoOwnerZOrder);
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
    internal struct ScreenRect { public int Left, Top, Right, Bottom; }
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
