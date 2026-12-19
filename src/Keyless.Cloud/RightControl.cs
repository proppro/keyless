using System.Runtime.InteropServices;
using System.Windows.Threading;
using Keyless.App.Native;
using Keyless.Core;

namespace Keyless.App;

/// <summary>Use the last-input timestamp to reject chords without reading text input.
/// No keyboard hook, key translation or idle polling while disconnected.</summary>
internal sealed class RightControl(Action start, Action<bool> finish) : IDisposable
{
    private readonly RightControlGesture _gesture = new();
    private readonly DispatcherTimer _clock = new(DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(28) };
    private bool _previous;
    private bool _active;
    private uint _firstInput;
    internal static bool Down => Hotkeys.IsDown(0xA3);

    public void Enable()
    {
        if (_clock.IsEnabled) return;
        _clock.Tick += Sample;
        _clock.Start();
    }

    public void Dispose()
    {
        _clock.Stop();
        _clock.Tick -= Sample;
        Reset();
    }

    public void Reset()
    {
        _active = false;
        _gesture.Reset();
    }

    private void Sample(object? sender, EventArgs e)
    {
        var down = Down;
        var chord = false;
        if (down && !_active)
        {
            var last = new LastInput { Size = 8 };
            if (!GetLastInputInfo(ref last)) chord = true;
            if (!_previous) _firstInput = last.Tick;
            chord |= last.Tick != _firstInput;
        }
        if (down)
            chord |= Hotkeys.IsDown(0xA2) || Hotkeys.IsDown(0x10) || Hotkeys.IsDown(0x12)
                  || Hotkeys.IsDown(0x5B) || Hotkeys.IsDown(0x5C);
        // RegisterHotKey(Escape) may not fire while Ctrl is held. Cover both
        // the recording samples and the release edge before permitting upload.
        if (_active) chord |= Hotkeys.IsDown(0x1B);
        if (down != _previous)
            _clock.Interval = TimeSpan.FromMilliseconds(down ? 14 : 28);
        _previous = down;
        switch (_gesture.Update(down, chord, true, Environment.TickCount64))
        {
            case HoldAction.Start: _active = true; start(); break;
            case HoldAction.Finish: _active = false; finish(false); break;
            case HoldAction.Cancel: _active = false; finish(true); break;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct LastInput { public uint Size, Tick; }

    [DllImport("user32.dll")]
    private static extern bool GetLastInputInfo(ref LastInput info);
}
