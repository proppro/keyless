using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using Keyless.App.Native;
using Keyless.Core;

namespace Keyless.App;

/// <summary>Use the last-input timestamp to reject chords without reading text input.
/// Background timer avoids Windows minimized-window WM_TIMER throttling while staying zero-allocation at rest.</summary>
internal sealed class RightControl(Action start, Action<bool> finish, Action? toggle = null,
    Func<bool>? allowCommand = null, Action? command = null) : IDisposable
{
    private readonly RightControlGesture _gesture = new();
    private readonly object _gate = new();
    private const int IdleMs = 30, HeldMs = 12;
    private Dispatcher? _dispatcher;
    private Timer? _timer;
    private bool _disposed;
    private bool _previous;
    private bool _active;
    private uint _firstInput;
    private Point _firstPt, _lastPt;
    private long _pressed, _released;
    private bool _tap, _command;
    internal static bool Down => Hotkeys.IsDown(0xA3);

    // Compare timestamps only. A new mouse/keyboard action during initial
    // focus resolution invalidates the right to bind a newly exposed editor.
    internal static uint? LastInputTick()
    {
        var input = new LastInput { Size = 8 };
        return GetLastInputInfo(ref input) ? input.Tick : null;
    }

    public bool Enable(nint hwnd)
    {
        lock (_gate)
        {
            if (_timer != null) return true;
            var dispatcher = HwndSource.FromHwnd(hwnd)?.Dispatcher ?? Application.Current?.Dispatcher;
            if (dispatcher == null) return false;
            _dispatcher = dispatcher;
            _disposed = false;
            _previous = false;
            ResetLocked();
            _timer = new Timer(Poll, null, IdleMs, Timeout.Infinite);
            return true;
        }
    }

    public void Dispose()
    {
        Timer? timer;
        lock (_gate)
        {
            _disposed = true;
            timer = _timer;
            _timer = null;
            _dispatcher = null;
            ResetLocked();
        }
        timer?.Dispose();
    }

    public void Reset()
    {
        lock (_gate) ResetLocked();
    }

    private void ResetLocked()
    {
        _active = _tap = _command = false;
        _released = 0;
        _gesture.Reset();
    }

    private void Poll(object? _)
    {
        Action? fire = null;
        Dispatcher? dispatcher;
        lock (_gate)
        {
            if (_disposed || _timer == null || _dispatcher == null) return;
            dispatcher = _dispatcher;
            var down = Down;
            long now = Environment.TickCount64;
            if (down && !_previous) { _pressed = now; _tap = true; }
            var chord = false;
            if (down && !_active)
            {
                var last = new LastInput { Size = 8 };
                if (!GetLastInputInfo(ref last)) chord = true;
                GetCursorPos(out var pt);
                if (!_previous)
                {
                    _firstInput = last.Tick;
                    _firstPt = pt;
                    _lastPt = pt;
                }
                else if (last.Tick != _firstInput)
                {
                    // Ignore tiny involuntary optical mouse drift (<= 8px, no mouse buttons held)
                    // while still immediately rejecting keyboard chords (Ctrl+C/V) or clicks.
                    bool pureMicroDrift = (pt.X != _lastPt.X || pt.Y != _lastPt.Y)
                        && Math.Abs(pt.X - _firstPt.X) <= 8 && Math.Abs(pt.Y - _firstPt.Y) <= 8
                        && !Hotkeys.IsDown(0x01) && !Hotkeys.IsDown(0x02) && !Hotkeys.IsDown(0x04);
                    if (pureMicroDrift)
                    {
                        _firstInput = last.Tick;
                        _lastPt = pt;
                    }
                    else
                    {
                        chord = true;
                    }
                }
            }
            if (down)
                chord |= Hotkeys.IsDown(0xA2) || Hotkeys.IsDown(0x10) || Hotkeys.IsDown(0x12)
                      || Hotkeys.IsDown(0x5B) || Hotkeys.IsDown(0x5C);
            // RegisterHotKey(Escape) may not fire while Ctrl is held. Cover both
            // the recording samples and the release edge before permitting upload.
            if (_active) chord |= Hotkeys.IsDown(0x1B);

            if (down && !_active && !_command && Hotkeys.IsDown(0x20) && allowCommand?.Invoke() == true
                && now - _pressed < RightControlGesture.HoldMilliseconds &&
                !Hotkeys.IsDown(0xA2) && !Hotkeys.IsDown(0x10) && !Hotkeys.IsDown(0x12) &&
                !Hotkeys.IsDown(0x5B) && !Hotkeys.IsDown(0x5C))
            {
                _command = true;
                _tap = false;
                _released = 0;
                _gesture.Reset();
                fire = command;
            }
            if (chord || _active) { _tap = false; _released = 0; }
            bool up = !down && _previous;
            _previous = down;

            if (fire == null && _command)
            {
                if (up)
                {
                    _command = false;
                    bool cancelled = Hotkeys.IsDown(0x1B);
                    fire = () => finish(cancelled);
                }
            }
            else if (fire == null)
            {
                if (up && _tap && now - _pressed < RightControlGesture.HoldMilliseconds)
                {
                    if (_released != 0 && now - _released <= 360)
                    {
                        _released = 0;
                        fire = toggle;
                    }
                    else _released = now;
                }
                switch (_gesture.Update(down, chord, true, Environment.TickCount64))
                {
                    case HoldAction.Start: _active = true; fire = start; break;
                    case HoldAction.Finish: _active = false; fire = () => finish(false); break;
                    case HoldAction.Cancel: _active = false; fire = () => finish(true); break;
                }
            }

            if (!_disposed && _timer != null)
                _timer.Change(down || _active || _command ? HeldMs : IdleMs, Timeout.Infinite);
        }

        if (fire != null)
            dispatcher.BeginInvoke(DispatcherPriority.Normal, fire);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct LastInput { public uint Size, Tick; }

    [StructLayout(LayoutKind.Sequential)]
    private struct Point { public int X, Y; }

    [DllImport("user32.dll")]
    private static extern bool GetLastInputInfo(ref LastInput info);
    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out Point point);
}
