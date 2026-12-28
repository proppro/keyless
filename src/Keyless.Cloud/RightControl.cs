using System.Runtime.InteropServices;
using System.Windows.Interop;
using Keyless.App.Native;
using Keyless.Core;
using Keyless.Core.V2;

namespace Keyless.App;

/// <summary>
/// Polling trigger adapter backed by pure Keyless.Core.V2.TriggerGesture.
/// - Auto mode (default): short tap (&lt;250ms) toggles hands-free recording with a 450ms double-tap guard
///   so muscle-memory double-taps NEVER immediately cancel the session; long hold (&gt;=250ms) is push-to-talk.
/// - Scans real non-trigger keys via GetAsyncKeyState instead of relying on GetLastInputInfo ticks,
///   eliminating Windows key auto-repeat false cancellations while still rejecting real Ctrl+C/V chords instantly.
/// </summary>
internal sealed class RightControl(Action startHold, Action<bool> finish, Action? startHandsFree = null,
    Func<bool>? allowCommand = null, Action? command = null, Action? press = null, Action? abandon = null,
    Func<int, bool>? triggerDown = null) : IDisposable
{
    private readonly TriggerGesture _gesture = new() { Mode = startHandsFree == null ? TriggerMode.HoldOnly : TriggerMode.Auto };
    private const nuint TimerId = 0x4B31;
    private const uint IdleMs = 15, HeldMs = 10;
    private HwndSource? _source;
    private bool _previous;
    private bool _command;
    private long _pressedAt;
    private int _trigger = 0xA3;

    public void SetMode(TriggerMode mode) => _gesture.Mode = mode;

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

    /// <summary>Keep gesture hands-free state synced when a session finishes from UI, silence, or error.</summary>
    public void NotifySessionEnded() => _gesture.NotifySessionEnded();

    public void Reset()
    {
        abandon?.Invoke();
        _command = false;
        _pressedAt = 0;
        _gesture.Reset();
    }

    /// <summary>
    /// Detects real chords (other modifiers, mouse clicks, or typing keys) without being fooled
    /// by Windows keyboard auto-repeat of the trigger key itself.
    /// </summary>
    private bool HasOtherKeyOrButtonDown()
    {
        // Other modifier keys
        if (_trigger != 0xA3 && Hotkeys.IsDown(0xA3)) return true; // RCTRL
        if (Hotkeys.IsDown(0xA2)) return true;                     // LCTRL
        if (Hotkeys.IsDown(0x10) || Hotkeys.IsDown(0xA0) || Hotkeys.IsDown(0xA1)) return true; // Shift
        if (Hotkeys.IsDown(0x12) || Hotkeys.IsDown(0xA4) || Hotkeys.IsDown(0xA5)) return true; // Alt
        if (Hotkeys.IsDown(0x5B) || Hotkeys.IsDown(0x5C)) return true;                         // Win

        // Mouse buttons (skip trigger if trigger is Mouse4/Mouse5)
        if (Hotkeys.IsDown(0x01) || Hotkeys.IsDown(0x02) || Hotkeys.IsDown(0x04)) return true;
        if (_trigger != 0x05 && Hotkeys.IsDown(0x05)) return true;
        if (_trigger != 0x06 && Hotkeys.IsDown(0x06)) return true;

        // Letters A-Z (0x41..0x5A) & Digits 0-9 (0x30..0x39) for Ctrl+C/V/A/Z/etc.
        for (int vk = 0x30; vk <= 0x39; vk++)
            if (Hotkeys.IsDown(vk)) return true;
        for (int vk = 0x41; vk <= 0x5A; vk++)
            if (Hotkeys.IsDown(vk)) return true;

        // Common navigation/edit/function keys (Tab, Enter, Backspace, Delete, Arrows, F1-F12 excluding trigger)
        int[] common = [0x08, 0x09, 0x0D, 0x21, 0x22, 0x23, 0x24, 0x25, 0x26, 0x27, 0x28, 0x2D, 0x2E];
        foreach (int vk in common)
            if (vk != _trigger && Hotkeys.IsDown(vk)) return true;
        for (int vk = 0x70; vk <= 0x7B; vk++)
            if (vk != _trigger && Hotkeys.IsDown(vk)) return true;

        return false;
    }

    private nint HandleTimer(nint hwnd, int message, nint wParam, nint lParam, ref bool handled)
    {
        if (message != 0x0113 || (nuint)wParam != TimerId || _source == null) return 0;
        handled = true;

        bool down = triggerDown?.Invoke(_trigger) ?? Hotkeys.IsDown(_trigger);
        long now = Environment.TickCount64;
        if (down && !_previous) _pressedAt = now;

        bool chord = down && triggerDown == null && HasOtherKeyOrButtonDown();
        bool esc = triggerDown == null && Hotkeys.IsDown(0x1B);

        if (down != _previous)
            SetTimer(hwnd, TimerId, down ? HeldMs : IdleMs, 0);

        // Optional Voice Command combo: Trigger + Space while held (only if enabled in settings)
        if (down && !_gesture.IsHolding && !_gesture.IsHandsFreeActive && !_command &&
            triggerDown == null && Hotkeys.IsDown(0x20) && allowCommand?.Invoke() == true &&
            now - _pressedAt < TriggerGesture.HoldThresholdMs && !chord)
        {
            _command = true;
            _gesture.Reset();
            abandon?.Invoke();
            command?.Invoke();
            _previous = down;
            return 0;
        }

        bool up = !down && _previous;
        _previous = down;

        if (_command)
        {
            if (up)
            {
                _command = false;
                finish(esc);
            }
            return 0;
        }

        // If space is pressed when voice commands are disabled, treat Space as a chord so Ctrl+Space IME toggle isn't hijacked!
        if (down && triggerDown == null && Hotkeys.IsDown(0x20))
            chord = true;

        var action = _gesture.Update(down, chord, esc, enabled: true, now);
        switch (action)
        {
            case TriggerAction.BeginPendingCapture:
                press?.Invoke();
                break;
            case TriggerAction.AbandonPendingCapture:
                abandon?.Invoke();
                break;
            case TriggerAction.StartHold:
                startHold();
                break;
            case TriggerAction.StartHandsFree:
                if (startHandsFree != null) startHandsFree();
                else startHold();
                break;
            case TriggerAction.Stop:
                finish(false);
                break;
            case TriggerAction.Cancel:
                finish(true);
                break;
        }
        return 0;
    }

    [DllImport("user32.dll")]
    private static extern nuint SetTimer(nint window, nuint id, uint interval, nint callback);
    [DllImport("user32.dll")]
    private static extern bool KillTimer(nint window, nuint id);

    [StructLayout(LayoutKind.Sequential)]
    private struct LastInput { public uint Size, Tick; }

    [DllImport("user32.dll")]
    private static extern bool GetLastInputInfo(ref LastInput info);
}
