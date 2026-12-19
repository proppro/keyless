using System.Runtime.InteropServices;
using System.Windows.Interop;

namespace Keyless.App;

// Reuse the WPF window and its small icon. No extra hidden window or second UI framework at rest.
internal sealed class TrayIcon : IDisposable
{
    private const uint Callback = 0x8000 + 61, GetIcon = 0x7F;
    private readonly uint _taskbarCreated = RegisterWindowMessage("TaskbarCreated");
    private readonly HwndSource _source;
    private readonly Action _restore, _quit;
    private IconData _data;
    internal bool Available { get; private set; }

    internal TrayIcon(nint window, Action restore, Action quit)
    {
        _source = HwndSource.FromHwnd(window)!;
        _restore = restore;
        _quit = quit;
        _data = new IconData
        {
            Size = (uint)Marshal.SizeOf<IconData>(), Window = window, Id = 1,
            Flags = 1 | 2 | 4, CallbackMessage = Callback, Tip = "Keyless · 按住右 Ctrl 说话"
        };
        _source.AddHook(Handle);
        Add();
    }

    private void Add()
    {
        _data.Icon = SendMessage(_data.Window, GetIcon, 0, 0);
        if (_data.Icon == 0) _data.Icon = LoadIcon(0, 32512);
        Available = Shell_NotifyIcon(0, ref _data);
    }

    private nint Handle(nint hwnd, int message, nint wParam, nint lParam, ref bool handled)
    {
        if (_taskbarCreated != 0 && message == _taskbarCreated)
        {
            Add();
            if (!Available) _source.Dispatcher.InvokeAsync(_restore);
        }
        if (message != Callback || wParam != _data.Id) return 0;
        handled = true;
        if (lParam == 0x202) _source.Dispatcher.InvokeAsync(_restore); // WM_LBUTTONUP
        if (lParam == 0x205 && GetCursorPos(out var position)) // WM_RBUTTONUP
        {
            var menu = CreatePopupMenu();
            if (menu == 0) return 0;
            try
            {
                AppendMenu(menu, 0, 1, "打开 Keyless");
                AppendMenu(menu, 0, 2, "退出");
                SetForegroundWindow(hwnd);
                var choice = TrackPopupMenu(menu, 0x102, position.X, position.Y, 0, hwnd, 0);
                PostMessage(hwnd, 0, 0, 0);
                if (choice == 1) _source.Dispatcher.InvokeAsync(_restore);
                if (choice == 2) _source.Dispatcher.InvokeAsync(_quit);
            }
            finally { DestroyMenu(menu); }
        }
        return 0;
    }

    public void Dispose()
    {
        _source.RemoveHook(Handle);
        if (Available) Shell_NotifyIcon(2, ref _data);
        Available = false;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct IconData
    {
        public uint Size;
        public nint Window;
        public uint Id, Flags, CallbackMessage;
        public nint Icon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Tip;
        public uint State, StateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string? Info;
        public uint Version;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string? Title;
        public uint InfoFlags;
        public Guid Guid;
        public nint BalloonIcon;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Point { public int X, Y; }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern bool Shell_NotifyIcon(uint operation, ref IconData data);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern uint RegisterWindowMessage(string message);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern nint LoadIcon(nint instance, nint icon);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern nint SendMessage(nint window, uint message, nint wParam, nint lParam);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool PostMessage(nint window, uint message, nint wParam, nint lParam);
    [DllImport("user32.dll")] private static extern nint CreatePopupMenu();
    [DllImport("user32.dll")] private static extern bool DestroyMenu(nint menu);
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out Point point);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(nint hwnd);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool AppendMenu(nint menu, uint flags, nuint id, string text);
    [DllImport("user32.dll")]
    private static extern uint TrackPopupMenu(nint menu, uint flags, int x, int y, int reserved, nint owner, nint rect);
}
