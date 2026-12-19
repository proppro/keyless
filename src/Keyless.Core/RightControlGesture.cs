namespace Keyless.Core;

public enum HoldAction { None, Start, Finish, Cancel }

/// <summary>One edge per hold. Ordinary Ctrl shortcuts must not open the microphone.</summary>
public sealed class RightControlGesture
{
    public const int HoldMilliseconds = 160;
    private enum Phase { Ready, Pending, Recording, Blocked }
    private Phase _phase = Phase.Blocked;
    private long _pressed;

    public HoldAction Update(bool down, bool chord, bool enabled, long now)
    {
        if (!down)
        {
            var finish = _phase == Phase.Recording;
            _phase = Phase.Ready;
            return !finish ? HoldAction.None : chord || !enabled ? HoldAction.Cancel : HoldAction.Finish;
        }
        if (!enabled || chord)
        {
            var cancel = _phase == Phase.Recording;
            _phase = Phase.Blocked;
            return cancel ? HoldAction.Cancel : HoldAction.None;
        }
        if (_phase == Phase.Ready)
        {
            _phase = Phase.Pending;
            _pressed = now;
        }
        if (_phase != Phase.Pending || now - _pressed < HoldMilliseconds) return HoldAction.None;
        _phase = Phase.Recording;
        return HoldAction.Start;
    }

    public void Reset() => _phase = Phase.Blocked;
}
