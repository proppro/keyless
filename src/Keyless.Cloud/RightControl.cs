using System.Runtime.InteropServices;
using System.Windows.Interop;
using Keyless.App.Native;
using Keyless.Core;

namespace Keyless.App;

/// <summary>Use the last-input timestamp to reject chords without reading text input.
/// No keyboard hook, key translation or idle polling while disconnected.</summary>
internal sealed class RightControl(Action start, Action<bool> finish, Action? toggle = null,
    Func<bool>? allowCommand = null, Action? command = null, Action? press = null, Action? abandon = null, Func<int, bool>? triggerDown = null) : IDisposable
{
    private readonly RightControlGesture _gesture = new();
    // Reuse the existing HWND. Avoid a managed dispatcher operation and timer allocation on every idle sample.
    private const nuint TimerId = 0x4B31;
    private const uint IdleMs = 15, HeldMs = 12;
    private HwndSource? _source;
    private bool _previous;
    private bool _active;
    private uint _firstInput;
    private bool _hasFirstPt;
    private Point _firstPt, _lastPt;
    private long _pressed, _released;
    private bool _tap, _command;
    private int _trigger = 0xA3;

    public void SetTrigger(DictationKey key)
    {
        int next = key switch
        {
            DictationKey.F8 => 0x77,
            DictationKey.Mouse4 => 0x05,
            DictationKey.Mouse5 => 0x06,
            _ => 0xA3
        };
        if (_trigger == next) return;
        _trigger = next;
        Reset();
        _previous = Hotkeys.IsDown(next);
    }

    // Compare timestamps only. A new mouse/keyboard action during initial
    // focus resolution invalidates the right to bind a newly exposed editor.
    internal static uint? LastInputTick()
    {
        var input = new LastInput { Size = 8 };
        return GetLastInputInfo(ref input) ? input.Tick : null;
    }

    public bool Enable(nint hwnd)
    {
        if (_source != null) return true;
        if (SetTimer(hwnd, TimerId, IdleMs, 0) == 0) return false;
        _source = HwndSource.FromHwnd(hwnd)!;
        _source.AddHook(HandleTimer);
        _previous = false;
        Reset();
        return true;
    }

    public void Dispose()
    {
        if (_source != null)
        {
            KillTimer(_source.Handle, TimerId);
            _source.RemoveHook(HandleTimer);
            _source = null;
        }
        Reset();
    }

    public void Reset()
    {
        abandon?.Invoke();
        _active = _tap = _command = false;
        _released = 0;
        _hasFirstPt = false;
        _gesture.Reset();
    }

    private nint HandleTimer(nint hwnd, int message, nint wParam, nint lParam, ref bool handled)
    {
        if (message != 0x0113 || (nuint)wParam != TimerId || _source == null) return 0;
        handled = true;
        // The timing probe supplies its own input stream. Other desktop activity must
        // not turn a simulated hold into a Ctrl shortcut.
        var down = triggerDown?.Invoke(_trigger) ?? Hotkeys.IsDown(_trigger);
        long now = Environment.TickCount64;
        if (down && !_previous) { _pressed = now; _tap = true; }
        var chord = false;
        if (down && !_active && triggerDown == null)
        {
            var last = new LastInput { Size = 8 };
            if (!GetLastInputInfo(ref last)) chord = true;
            bool hasCursor = GetCursorPos(out var pt);
            if (!_previous)
            {
                _firstInput = last.Tick;
                _hasFirstPt = hasCursor;
                _firstPt = pt;
                _lastPt = pt;
            }
            else if (last.Tick != _firstInput)
            {
                // Ignore tiny involuntary optical mouse drift (<= 8px, no mouse buttons pressed)
                // while still rejecting keyboard chords (Ctrl+C/V) and clicks.
                bool pureMicroDrift = hasCursor && _hasFirstPt
                    && (pt.X != _lastPt.X || pt.Y != _lastPt.Y)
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
            chord |= (_trigger != 0xA3 && Hotkeys.IsDown(0xA3)) || Hotkeys.IsDown(0xA2) || Hotkeys.IsDown(0x10) || Hotkeys.IsDown(0x12)
                  || Hotkeys.IsDown(0x5B) || Hotkeys.IsDown(0x5C);
        // RegisterHotKey(Escape) may not fire while Ctrl is held. Cover both
        // the recording samples and the release edge before permitting upload.
        if (_active) chord |= Hotkeys.IsDown(0x1B);
        if (down && !_previous && !chord) press?.Invoke();
        if (down != _previous)
            SetTimer(hwnd, TimerId, down ? HeldMs : IdleMs, 0);
        if (down && !_active && !_command && Hotkeys.IsDown(0x20) && allowCommand?.Invoke() == true
            && now - _pressed < RightControlGesture.HoldMilliseconds &&
            (_trigger == 0xA3 || !Hotkeys.IsDown(0xA3)) && !Hotkeys.IsDown(0xA2) && !Hotkeys.IsDown(0x10) && !Hotkeys.IsDown(0x12) &&
            !Hotkeys.IsDown(0x5B) && !Hotkeys.IsDown(0x5C))
        {
            _command = true;
            _tap = false;
            _released = 0;
            _gesture.Reset();
            command?.Invoke();
        }
        if (chord || _active) { _tap = false; _released = 0; }
        bool up = !down && _previous;
        _previous = down;
        if (_command)
        {
            if (up) { _command = false; finish(Hotkeys.IsDown(0x1B)); }
            return 0;
        }
        if (up && _tap && now - _pressed < RightControlGesture.HoldMilliseconds)
        {
            if (_released != 0 && now - _released <= 360)
            {
                _released = 0;
                toggle?.Invoke();
            }
            else _released = now;
        }
        if (up || chord) abandon?.Invoke();
        switch (_gesture.Update(down, chord, true, Environment.TickCount64))
        {
            case HoldAction.Start: _active = true; start(); break;
            case HoldAction.Finish: _active = false; finish(false); break;
            case HoldAction.Cancel: _active = false; finish(true); break;
        }
        return 0;
    }

    [DllImport("user32.dll")]
    private static extern nuint SetTimer(nint window, nuint id, uint interval, nint callback);
    [DllImport("user32.dll")]
    private static extern bool KillTimer(nint window, nuint id);

    [StructLayout(LayoutKind.Sequential)]
    private struct LastInput { public uint Size, Tick; }

    [StructLayout(LayoutKind.Sequential)]
    private struct Point { public int X, Y; }

    [DllImport("user32.dll")]
    private static extern bool GetLastInputInfo(ref LastInput info);
    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out Point point);
}
