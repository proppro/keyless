using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using Luozi.App.Native;
using Screen = System.Windows.Forms.Screen;

namespace Luozi.App;

public partial class OverlayWindow : Window
{
    private readonly DispatcherTimer _hide = new();
    public event Action? Finish;
    public event Action? Cancel;
    public event Action? Open;

    public OverlayWindow()
    {
        InitializeComponent();
        _hide.Tick += (_, _) => Dismiss();
        SourceInitialized += (_, _) =>
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            const int exStyle = -20;
            const int noActivate = 0x08000000, toolWindow = 0x80;
            SetWindowLongPtr(hwnd, exStyle, GetWindowLongPtr(hwnd, exStyle) | noActivate | toolWindow);
        };
    }

    public void Begin()
    {
        _hide.Stop();
        Timer.Text = "00:00";
        Meter.Reset();
        FinishButton.IsEnabled = true;
        RecordingStrip.Visibility = Visibility.Visible;
        Notice.Visibility = Visibility.Collapsed;
        Present();
    }

    public void UpdateLevel(float value, string time)
    {
        Meter.Push(value);
        Timer.Text = time;
    }

    public void ShowNotice(string message, int milliseconds = 2000)
    {
        _hide.Stop();
        NoticeText.Text = message;
        RecordingStrip.Visibility = Visibility.Collapsed;
        Notice.Visibility = Visibility.Visible;
        if (!IsVisible) Present();
        if (milliseconds <= 0) return;
        _hide.Interval = TimeSpan.FromMilliseconds(milliseconds);
        _hide.Start();
    }

    public void Dismiss()
    {
        _hide.Stop();
        Hide();
    }

    private void Present()
    {
        var area = Screen.FromHandle(InputTarget.GetForegroundWindow()).WorkingArea;
        var window = new WindowInteropHelper(this).EnsureHandle();
        // Monitor work areas are physical pixels. Position twice to account for per-monitor DPI changes.
        Position();
        Show();
        Position();

        void Position()
        {
            var scale = Math.Max(1, GetDpiForWindow(window) / 96d);
            var x = area.Left + (area.Width - Width * scale) / 2;
            var y = area.Bottom - (Height + 30) * scale;
            SetWindowPos(window, -1, (int)x, (int)y, 0, 0, 0x0001 | 0x0010);
        }
    }

    private void FinishClick(object sender, RoutedEventArgs e) => Finish?.Invoke();
    private void DismissClick(object sender, RoutedEventArgs e) => Cancel?.Invoke();
    private void OpenClick(object sender, RoutedEventArgs e) => Open?.Invoke();

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern nint GetWindowLongPtr(nint window, int index);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    private static extern nint SetWindowLongPtr(nint window, int index, nint value);
    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(nint window);
    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(nint window, nint insertAfter, int x, int y, int w, int h, uint flags);
}
