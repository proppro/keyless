namespace Keyless.Core.V2;

public enum SessionStage
{
    Idle,
    Preparing,
    Listening,
    Finalizing,
    Polishing,
    Checking,
    Delivering,
    Ended
}

public enum SessionTrigger { Hold, HandsFree, Button, ManualPolish }

public enum DeliveryDisposition
{
    None,
    Submitted,
    Confirmed,
    Uncertain,
    AppApplied,
    Preview,
    Blocked,
    Cancelled,
    Failed
}

public enum TextChoice { None, Raw, Base, Polished, Manual }

public sealed record ResultRecord(
    Guid ResultId,
    Guid SessionId,
    DateTimeOffset CreatedUtc,
    string AppName,
    string RawText,
    string BaseText,
    string FinalText,
    TextChoice Choice,
    DeliveryDisposition Disposition,
    string[] Reasons,
    string? ObservedUpdate = null);

public sealed record DiagnosticsRecord(
    Guid SessionId,
    string Stage,
    long ElapsedMs,
    long AudioMs,
    long AsrTailMs,
    long EditMs,
    int TermCount,
    int ContextRecords,
    TextChoice Choice,
    DeliveryDisposition Result,
    string[] Reasons,
    DateTimeOffset TimestampUtc);

public sealed record SessionState
{
    public static readonly SessionState Initial = new();

    public Guid SessionId { get; init; }
    public Guid ResultId { get; init; }
    public SessionStage Stage { get; init; } = SessionStage.Idle;
    public SessionTrigger Trigger { get; init; }
    public bool DirectWriteEnabled { get; init; } = true;
    public bool TargetValid { get; init; } = true;
    public bool TargetProtected { get; init; }
    public bool PermitConsumed { get; init; }
    public long StartedAtMs { get; init; }
    public long StoppedAtMs { get; init; }
    public long Sequence { get; init; }
    public string PartialText { get; init; } = "";
    public string RawText { get; init; } = "";
    public string BaseText { get; init; } = "";
    public string CandidateText { get; init; } = "";
    public string FinalText { get; init; } = "";
    public TextChoice Choice { get; init; } = TextChoice.None;
    public DeliveryDisposition Disposition { get; init; } = DeliveryDisposition.None;
    public string[] Reasons { get; init; } = [];

    public bool IsActive => Stage is not (SessionStage.Idle or SessionStage.Ended);
    public bool CanBegin => !IsActive;
    public bool CanStop => Stage is SessionStage.Preparing or SessionStage.Listening;
    public bool CanCancel => IsActive && Stage != SessionStage.Delivering && !PermitConsumed;
}

public abstract record SessionEvent(Guid SessionId, long NowMs);
public sealed record BeginSessionEvent(Guid SessionId, long NowMs, SessionTrigger Trigger, bool DirectWriteEnabled, bool TargetProtected = false) : SessionEvent(SessionId, NowMs);
public sealed record CaptureReadyEvent(Guid SessionId, long NowMs) : SessionEvent(SessionId, NowMs);
public sealed record PromoteToHandsFreeEvent(Guid SessionId, long NowMs) : SessionEvent(SessionId, NowMs);
public sealed record PartialTranscriptEvent(Guid SessionId, long NowMs, string Text) : SessionEvent(SessionId, NowMs);
public sealed record StopSessionEvent(Guid SessionId, long NowMs) : SessionEvent(SessionId, NowMs);
public sealed record CancelSessionEvent(Guid SessionId, long NowMs, string Reason = "USER_CANCELLED") : SessionEvent(SessionId, NowMs);
public sealed record TargetInvalidatedEvent(Guid SessionId, long NowMs, bool Protected, string Reason = "TARGET_CHANGED") : SessionEvent(SessionId, NowMs);
public sealed record AsrFinalEvent(Guid SessionId, long NowMs, string RawText, string BaseText, bool NeedsPolish) : SessionEvent(SessionId, NowMs);
public sealed record AsrFailedEvent(Guid SessionId, long NowMs, string Reason = "ASR_INCOMPLETE") : SessionEvent(SessionId, NowMs);
public sealed record PolishCompletedEvent(Guid SessionId, long NowMs, string FinalText, TextChoice Choice, bool RequiresReview, string[] Reasons) : SessionEvent(SessionId, NowMs);
public sealed record PolishTimedOutEvent(Guid SessionId, long NowMs) : SessionEvent(SessionId, NowMs);
public sealed record DeliveryCompletedEvent(Guid SessionId, long NowMs, DeliveryDisposition Disposition, string[] Reasons) : SessionEvent(SessionId, NowMs);

public abstract record SessionEffect;
public sealed record StartCaptureEffect(Guid SessionId) : SessionEffect;
public sealed record StopCaptureEffect(Guid SessionId) : SessionEffect;
public sealed record AbortCaptureEffect(Guid SessionId) : SessionEffect;
public sealed record StartPolishEffect(Guid SessionId, string RawText, string BaseText, int BudgetMs) : SessionEffect;
public sealed record ExecuteDeliveryEffect(Guid SessionId, Guid ResultId, string FinalText, long DeadlineMs) : SessionEffect;
public sealed record PublishResultEffect(Guid SessionId, Guid ResultId, string FinalText, TextChoice Choice, DeliveryDisposition Disposition, string[] Reasons) : SessionEffect;

public sealed record SessionTransition(SessionState State, SessionEffect[] Effects, bool Accepted = true, string? RejectReason = null);

/// <summary>
/// Pure, serial finite-state coordinator for a Keyless v2 dictation session.
/// Guarantees monotonic 8s auto-delivery budget, single atomic write permit,
/// stale-callback isolation, and smooth Preparing-stage short-tap promotion.
/// </summary>
public static class SessionCoordinator
{
    public const int AutoDeliveryBudgetMs = 9_000;
    public const int PolishCeilingMs = 8_500;
    public const int MinPolishBudgetMs = 650;
    public const int NormalPolishTimeoutMs = 5_000;
    public const int ComplexPolishTimeoutMs = 7_000;
    public const int AsrTailLimitMs = 12_000;

    public static SessionTransition Reduce(SessionState state, SessionEvent ev)
    {
        if (ev is BeginSessionEvent begin)
        {
            if (state.IsActive)
                return new(state, [], Accepted: false, RejectReason: "Busy");

            if (begin.TargetProtected)
            {
                var blocked = new SessionState
                {
                    SessionId = begin.SessionId,
                    ResultId = Guid.Empty,
                    Stage = SessionStage.Ended,
                    Trigger = begin.Trigger,
                    DirectWriteEnabled = begin.DirectWriteEnabled,
                    TargetValid = false,
                    TargetProtected = true,
                    StartedAtMs = begin.NowMs,
                    StoppedAtMs = begin.NowMs,
                    Sequence = state.Sequence + 1,
                    Disposition = DeliveryDisposition.Blocked,
                    Reasons = ["PROTECTED_FIELD"]
                };
                return new(blocked, []);
            }

            var next = new SessionState
            {
                SessionId = begin.SessionId,
                ResultId = Guid.NewGuid(),
                Stage = SessionStage.Preparing,
                Trigger = begin.Trigger,
                DirectWriteEnabled = begin.DirectWriteEnabled,
                TargetValid = true,
                StartedAtMs = begin.NowMs,
                Sequence = state.Sequence + 1
            };
            return new(next, [new StartCaptureEffect(begin.SessionId)]);
        }

        // Strict session isolation: ignore stale callbacks from previous sessions.
        if (!state.IsActive || ev.SessionId != state.SessionId)
            return new(state, [], Accepted: false, RejectReason: "StaleSession");

        return ev switch
        {
            CaptureReadyEvent when state.Stage == SessionStage.Preparing =>
                new(state with { Stage = SessionStage.Listening, Sequence = state.Sequence + 1 }, []),

            // If a short tap releases while capture is still opening, keep recording hands-free!
            PromoteToHandsFreeEvent when state.Stage is SessionStage.Preparing or SessionStage.Listening =>
                new(state with { Trigger = SessionTrigger.HandsFree, Sequence = state.Sequence + 1 }, []),

            PartialTranscriptEvent part when state.Stage is SessionStage.Listening or SessionStage.Finalizing =>
                new(state with { PartialText = part.Text, Sequence = state.Sequence + 1 }, []),

            TargetInvalidatedEvent invalid => HandleTargetInvalidated(state, invalid),

            StopSessionEvent stop => HandleStop(state, stop),

            CancelSessionEvent cancel => HandleCancel(state, cancel),

            AsrFinalEvent asr when state.Stage is SessionStage.Listening or SessionStage.Finalizing =>
                HandleAsrFinal(state, asr),

            AsrFailedEvent fail when state.Stage is SessionStage.Preparing or SessionStage.Listening or SessionStage.Finalizing =>
                EndSession(state, DeliveryDisposition.Failed, [fail.Reason], abortCapture: true),

            PolishCompletedEvent polished when state.Stage == SessionStage.Polishing =>
                DecideDelivery(state with
                {
                    CandidateText = polished.FinalText,
                    FinalText = polished.FinalText,
                    Choice = polished.Choice,
                    Reasons = MergeReasons(state.Reasons, polished.Reasons)
                }, polished.NowMs, polished.RequiresReview),

            PolishTimedOutEvent timeout when state.Stage == SessionStage.Polishing =>
                DecideDelivery(state with
                {
                    FinalText = state.BaseText,
                    Choice = TextChoice.Base,
                    Reasons = MergeReasons(state.Reasons, ["POLISH_TIMEOUT"])
                }, timeout.NowMs, requiresReview: false),

            DeliveryCompletedEvent delivered when state.Stage == SessionStage.Delivering =>
                new(state with
                {
                    Stage = SessionStage.Ended,
                    Disposition = delivered.Disposition,
                    Reasons = MergeReasons(state.Reasons, delivered.Reasons),
                    Sequence = state.Sequence + 1
                }, [new PublishResultEffect(state.SessionId, state.ResultId, state.FinalText, state.Choice,
                    delivered.Disposition, MergeReasons(state.Reasons, delivered.Reasons))]),

            _ => new(state, [], Accepted: false, RejectReason: "InvalidStage")
        };
    }

    private static SessionTransition HandleTargetInvalidated(SessionState state, TargetInvalidatedEvent invalid)
    {
        if (invalid.Protected)
        {
            if (state.Stage == SessionStage.Delivering || state.PermitConsumed)
                return new(state, [], Accepted: false, RejectReason: "TooLate");
            return EndSession(state with { TargetValid = false, TargetProtected = true },
                DeliveryDisposition.Blocked, ["PROTECTED_FIELD"], abortCapture: true);
        }

        var updated = state with
        {
            TargetValid = false,
            Reasons = MergeReasons(state.Reasons, [invalid.Reason]),
            Sequence = state.Sequence + 1
        };
        return new(updated, []);
    }

    private static SessionTransition HandleStop(SessionState state, StopSessionEvent stop)
    {
        if (state.Stage == SessionStage.Preparing)
        {
            // Never abruptly swallow an intended tap if mic wasn't ready yet unless explicitly stopped.
            return EndSession(state with { StoppedAtMs = stop.NowMs }, DeliveryDisposition.Cancelled, ["STOPPED_BEFORE_CAPTURE"], abortCapture: true);
        }
        if (state.Stage != SessionStage.Listening)
            return new(state, [], Accepted: false, RejectReason: "AlreadyStopping");

        var next = state with
        {
            Stage = SessionStage.Finalizing,
            StoppedAtMs = stop.NowMs,
            Sequence = state.Sequence + 1
        };
        return new(next, [new StopCaptureEffect(state.SessionId)]);
    }

    private static SessionTransition HandleCancel(SessionState state, CancelSessionEvent cancel)
    {
        if (state.Stage == SessionStage.Delivering || state.PermitConsumed)
            return new(state, [], Accepted: false, RejectReason: "TooLate");
        return EndSession(state, DeliveryDisposition.Cancelled, [cancel.Reason], abortCapture: true);
    }

    private static SessionTransition HandleAsrFinal(SessionState state, AsrFinalEvent asr)
    {
        long stoppedAt = state.StoppedAtMs > 0 ? state.StoppedAtMs : asr.NowMs;
        if (string.IsNullOrWhiteSpace(asr.RawText))
            return EndSession(state with { StoppedAtMs = stoppedAt }, DeliveryDisposition.Failed, ["ASR_EMPTY"], abortCapture: false);

        var updated = state with
        {
            StoppedAtMs = stoppedAt,
            RawText = asr.RawText,
            BaseText = string.IsNullOrWhiteSpace(asr.BaseText) ? asr.RawText : asr.BaseText,
            FinalText = string.IsNullOrWhiteSpace(asr.BaseText) ? asr.RawText : asr.BaseText,
            Choice = TextChoice.Base,
            Sequence = state.Sequence + 1
        };

        long elapsedSinceStop = Math.Max(0, asr.NowMs - stoppedAt);
        int polishBudget = (int)Math.Min(NormalPolishTimeoutMs, PolishCeilingMs - elapsedSinceStop);

        if (asr.NeedsPolish && polishBudget >= MinPolishBudgetMs && state.TargetValid)
        {
            return new(updated with { Stage = SessionStage.Polishing },
                [new StartPolishEffect(state.SessionId, updated.RawText, updated.BaseText, polishBudget)]);
        }

        if (asr.NeedsPolish && polishBudget < MinPolishBudgetMs)
        {
            updated = updated with { Reasons = MergeReasons(updated.Reasons, ["POLISH_BUDGET_LOW"]) };
        }

        return DecideDelivery(updated, asr.NowMs, requiresReview: false);
    }

    private static SessionTransition DecideDelivery(SessionState state, long nowMs, bool requiresReview)
    {
        long stoppedAt = state.StoppedAtMs > 0 ? state.StoppedAtMs : nowMs;
        long deadlineMs = stoppedAt + AutoDeliveryBudgetMs;
        bool expired = nowMs >= deadlineMs;

        if (requiresReview || !state.DirectWriteEnabled || !state.TargetValid || expired || state.PermitConsumed)
        {
            var reasons = state.Reasons;
            if (expired) reasons = MergeReasons(reasons, ["DELIVERY_DEADLINE"]);
            if (!state.DirectWriteEnabled) reasons = MergeReasons(reasons, ["PREVIEW_MODE"]);
            if (requiresReview) reasons = MergeReasons(reasons, ["REVIEW_REQUIRED"]);

            var ended = state with
            {
                Stage = SessionStage.Ended,
                Disposition = DeliveryDisposition.Preview,
                Reasons = reasons,
                Sequence = state.Sequence + 1
            };
            return new(ended, [new PublishResultEffect(state.SessionId, state.ResultId, state.FinalText,
                state.Choice, DeliveryDisposition.Preview, reasons)]);
        }

        var delivering = state with
        {
            Stage = SessionStage.Delivering,
            PermitConsumed = true,
            Sequence = state.Sequence + 1
        };
        return new(delivering, [new ExecuteDeliveryEffect(state.SessionId, state.ResultId, state.FinalText, deadlineMs)]);
    }

    private static SessionTransition EndSession(SessionState state, DeliveryDisposition disposition, string[] reasons, bool abortCapture)
    {
        var merged = MergeReasons(state.Reasons, reasons);
        var ended = state with
        {
            Stage = SessionStage.Ended,
            Disposition = disposition,
            Reasons = merged,
            Sequence = state.Sequence + 1
        };
        SessionEffect[] effects = abortCapture ? [new AbortCaptureEffect(state.SessionId)] : [];
        return new(ended, effects);
    }

    private static string[] MergeReasons(string[] existing, string[] added)
    {
        if (added.Length == 0) return existing;
        var list = new List<string>(existing.Length + added.Length);
        foreach (var r in existing) if (!string.IsNullOrEmpty(r) && !list.Contains(r)) list.Add(r);
        foreach (var r in added) if (!string.IsNullOrEmpty(r) && !list.Contains(r)) list.Add(r);
        return list.ToArray();
    }
}

/// <summary>
/// Short-lived in-memory result inbox (max 8 items, 10 min TTL).
/// FIFO evicts the oldest entry when full and NEVER blocks starting a new dictation.
/// </summary>
public sealed class ResultInbox(int maxItems = 8, TimeSpan? ttl = null)
{
    private readonly TimeSpan _ttl = ttl ?? TimeSpan.FromMinutes(10);
    private readonly Lock _gate = new();
    private readonly List<ResultRecord> _items = new(maxItems);

    public bool Add(ResultRecord record, DateTimeOffset nowUtc)
    {
        lock (_gate)
        {
            PruneLocked(nowUtc);
            bool evicted = false;
            if (_items.Count >= maxItems)
            {
                _items.RemoveAt(0);
                evicted = true;
            }
            _items.Add(record);
            return evicted;
        }
    }

    public ResultRecord? Get(Guid resultId, DateTimeOffset nowUtc)
    {
        lock (_gate)
        {
            PruneLocked(nowUtc);
            return _items.FirstOrDefault(r => r.ResultId == resultId);
        }
    }

    public ResultRecord[] List(DateTimeOffset nowUtc)
    {
        lock (_gate)
        {
            PruneLocked(nowUtc);
            return _items.AsEnumerable().Reverse().ToArray();
        }
    }

    public bool Discard(Guid resultId)
    {
        lock (_gate)
            return _items.RemoveAll(r => r.ResultId == resultId) > 0;
    }

    public void Clear()
    {
        lock (_gate) _items.Clear();
    }

    private void PruneLocked(DateTimeOffset nowUtc)
    {
        _items.RemoveAll(r => nowUtc - r.CreatedUtc > _ttl);
    }
}

/// <summary>
/// D18: In-memory, no-body diagnostic telemetry ring buffer (cleared on process exit).
/// Never stores transcript text, prompts, clipboard data, or credentials.
/// </summary>
public sealed class DiagnosticsRing(int capacity = 64)
{
    private readonly Lock _gate = new();
    private readonly Queue<DiagnosticsRecord> _records = new(capacity);

    public void Record(DiagnosticsRecord record)
    {
        lock (_gate)
        {
            while (_records.Count >= capacity) _records.Dequeue();
            _records.Enqueue(record);
        }
    }

    public DiagnosticsRecord[] Snapshot()
    {
        lock (_gate) return _records.ToArray();
    }

    public void Clear()
    {
        lock (_gate) _records.Clear();
    }
}
