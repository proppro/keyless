namespace Keyless.Core.V2;

public enum TriggerMode { Auto, HoldOnly, TapToggle }

public enum TriggerAction
{
    None,
    BeginPendingCapture,
    AbandonPendingCapture,
    StartHold,
    StartHandsFree,
    Stop,
    Cancel
}

/// <summary>
/// Pure, deterministic trigger state machine for Right Ctrl / F8 / Mouse side buttons.
/// Fixes short-tap / accidental double-tap immediate-stop issues and prevents chord conflicts.
/// </summary>
public sealed class TriggerGesture
{
    public const int HoldThresholdMs = 250;
    public const int HoldOnlyThresholdMs = 120;
    public const int HandsFreeGraceMs = 450;

    private enum KeyPhase { Ready, Candidate, Holding, Blocked }

    private KeyPhase _phase = KeyPhase.Blocked;
    private long _pressedAt;
    private long _handsFreeStartedAt;
    private bool _handsFreeActive;
    private bool _pendingNotified;

    public TriggerMode Mode { get; set; } = TriggerMode.Auto;
    public bool IsHandsFreeActive => _handsFreeActive;
    public bool IsHolding => _phase == KeyPhase.Holding;

    /// <summary>
    /// Sync external session stop/end (e.g. UI stop button, silence timeout, Esc, or error)
    /// so the next short-tap cleanly starts a new session instead of emitting a stale Stop.
    /// </summary>
    public void NotifySessionEnded()
    {
        _handsFreeActive = false;
        _handsFreeStartedAt = 0;
        if (_phase == KeyPhase.Holding) _phase = KeyPhase.Blocked;
    }

    public void Reset()
    {
        _phase = KeyPhase.Blocked;
        _pressedAt = 0;
        _handsFreeActive = false;
        _handsFreeStartedAt = 0;
        _pendingNotified = false;
    }

    public TriggerAction Update(bool down, bool chord, bool escapeDown, bool enabled, long nowMs)
    {
        if (escapeDown && (_handsFreeActive || _phase is KeyPhase.Holding or KeyPhase.Candidate))
        {
            bool wasActive = _handsFreeActive || _phase == KeyPhase.Holding;
            bool wasPending = _pendingNotified;
            _handsFreeActive = false;
            _handsFreeStartedAt = 0;
            _pendingNotified = false;
            _phase = down ? KeyPhase.Blocked : KeyPhase.Ready;
            return wasActive ? TriggerAction.Cancel : wasPending ? TriggerAction.AbandonPendingCapture : TriggerAction.None;
        }

        if (!down)
        {
            var prev = _phase;
            bool wasPending = _pendingNotified;
            _phase = KeyPhase.Ready;
            _pendingNotified = false;

            if (prev == KeyPhase.Holding)
                return chord || !enabled ? TriggerAction.Cancel : TriggerAction.Stop;

            if (prev == KeyPhase.Candidate)
            {
                if (chord || !enabled)
                    return wasPending ? TriggerAction.AbandonPendingCapture : TriggerAction.None;

                if (Mode == TriggerMode.HoldOnly)
                    return wasPending ? TriggerAction.AbandonPendingCapture : TriggerAction.None;

                // Short tap (< HoldThresholdMs): Auto or TapToggle
                if (_handsFreeActive)
                {
                    // Muscle-memory double-tap guard: a quick second tap within 450ms of entering
                    // hands-free must NOT accidentally kill the recording that just started.
                    if (nowMs - _handsFreeStartedAt < HandsFreeGraceMs)
                        return TriggerAction.None;

                    _handsFreeActive = false;
                    _handsFreeStartedAt = 0;
                    return TriggerAction.Stop;
                }

                _handsFreeActive = true;
                _handsFreeStartedAt = nowMs;
                return TriggerAction.StartHandsFree;
            }

            return TriggerAction.None;
        }

        // Key is physically down
        if (!enabled || chord)
        {
            bool wasHolding = _phase == KeyPhase.Holding;
            bool wasPending = _pendingNotified;
            _phase = KeyPhase.Blocked;
            _pendingNotified = false;
            if (wasHolding) return TriggerAction.Cancel;
            if (wasPending) return TriggerAction.AbandonPendingCapture;
            return TriggerAction.None;
        }

        if (_phase == KeyPhase.Ready)
        {
            _phase = KeyPhase.Candidate;
            _pressedAt = nowMs;
            // Immediately warm local capture buffer only when idle so zero opening syllables are lost.
            if (!_handsFreeActive)
            {
                _pendingNotified = true;
                return TriggerAction.BeginPendingCapture;
            }
            return TriggerAction.None;
        }

        if (_phase == KeyPhase.Candidate)
        {
            if (Mode == TriggerMode.TapToggle) return TriggerAction.None;

            int threshold = Mode == TriggerMode.HoldOnly ? HoldOnlyThresholdMs : HoldThresholdMs;
            if (nowMs - _pressedAt >= threshold)
            {
                _pendingNotified = false;
                if (_handsFreeActive)
                {
                    // Already recording hands-free; pressing & holding stops cleanly upon release or immediately.
                    if (nowMs - _handsFreeStartedAt < HandsFreeGraceMs)
                    {
                        _phase = KeyPhase.Blocked;
                        return TriggerAction.None;
                    }
                    _handsFreeActive = false;
                    _handsFreeStartedAt = 0;
                    _phase = KeyPhase.Blocked;
                    return TriggerAction.Stop;
                }
                _phase = KeyPhase.Holding;
                return TriggerAction.StartHold;
            }
        }

        return TriggerAction.None;
    }
}
