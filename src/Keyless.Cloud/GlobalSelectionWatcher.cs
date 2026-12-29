using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace Keyless.App.Native;

/// <summary>
/// Lightweight global mouse watcher for "Select to Remember" (Plan A1 + Plan A2):
/// - Plan A1: After dragging or double-clicking to select text anywhere (non-terminal/non-password),
///   notifies UI to check UIA selection (zero clipboard touch) and show the non-activating [记] pill.
/// - Plan A2: Alt + Right-Click anywhere immediately opens the QuickRememberMenu (with safe Ctrl+C fallback).
/// Always returns from WH_MOUSE_LL in &lt;0.1ms so mouse responsiveness is never affected.
/// </summary>
internal sealed class GlobalSelectionWatcher : IDisposable
{
    private const int WhMouseLl = 14;
    private const int WmLButtonDown = 0x0201;
    private const int WmLButtonUp = 0x0202;
    private const int WmRButtonUp = 0x0205;

    [StructLayout(LayoutKind.Sequential)]
    private struct Point32 { public int X, Y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MsLlHookStruct
    {
        public Point32 Pt;
        public uint MouseData;
        public uint Flags;
        public uint Time;
        public nuint ExtraInfo;
    }

    private delegate nint HookProc(int code, nint wParam, nint lParam);

    private readonly HookProc _proc;
    private nint _hook;
    private Point32 _downPt;
    private long _lastClickAt;
    private Point32 _lastClickPt;

    public event Action? SelectionLikelyCompleted;
    public event Action? AltRightClicked;

    public GlobalSelectionWatcher()
    {
        _proc = OnMouse;
    }

    public void SetEnabled(bool enabled)
    {
        if (enabled && _hook == 0)
        {
            _hook = SetWindowsHookEx(WhMouseLl, _proc, 0, 0);
        }
        else if (!enabled && _hook != 0)
        {
            UnhookWindowsHookEx(_hook);
            _hook = 0;
        }
    }

    private nint OnMouse(int code, nint wParam, nint lParam)
    {
        if (code >= 0)
        {
            int msg = (int)wParam;
            if (msg == WmLButtonDown)
            {
                var info = Marshal.PtrToStructure<MsLlHookStruct>(lParam);
                _downPt = info.Pt;
            }
            else if (msg == WmLButtonUp)
            {
                var info = Marshal.PtrToStructure<MsLlHookStruct>(lParam);
                long now = Environment.TickCount64;
                int dragDist = Math.Abs(info.Pt.X - _downPt.X) + Math.Abs(info.Pt.Y - _downPt.Y);
                bool isDoubleClick = now - _lastClickAt <= 450 &&
                    Math.Abs(info.Pt.X - _lastClickPt.X) + Math.Abs(info.Pt.Y - _lastClickPt.Y) <= 8;
                _lastClickAt = now;
                _lastClickPt = info.Pt;

                if (dragDist >= 8 || isDoubleClick)
                    SelectionLikelyCompleted?.Invoke();
            }
            else if (msg == WmRButtonUp)
            {
                // Plan A2: Alt + Right-Click globally opens the QuickRememberMenu
                if (Hotkeys.IsDown(0x12) && !Hotkeys.IsDown(0x11) && !Hotkeys.IsDown(0x10))
                    AltRightClicked?.Invoke();
            }
        }
        return CallNextHookEx(_hook, code, wParam, lParam);
    }

    public void Dispose()
    {
        SetEnabled(false);
        GC.KeepAlive(_proc);
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern nint SetWindowsHookEx(int idHook, HookProc lpfn, nint hMod, uint dwThreadId);
    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnhookWindowsHookEx(nint hhk);
    [DllImport("user32.dll")]
    private static extern nint CallNextHookEx(nint hhk, int nCode, nint wParam, nint lParam);
}
