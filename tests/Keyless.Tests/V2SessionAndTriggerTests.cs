using Keyless.Core.V2;

namespace Keyless.Tests;

public sealed class V2SessionAndTriggerTests
{
    [Fact]
    public void AutoShortTapStartsHandsFreeAndIgnoresAccidentalDoubleTapWithinGraceWindow()
    {
        var g = new TriggerGesture { Mode = TriggerMode.Auto };
        // Initialize ready state (key up)
        Assert.Equal(TriggerAction.None, g.Update(down: false, chord: false, escapeDown: false, enabled: true, nowMs: 0));

        // 1st short tap (80ms) -> begins pending, then enters hands-free on release
        Assert.Equal(TriggerAction.BeginPendingCapture, g.Update(true, false, false, true, 100));
        Assert.Equal(TriggerAction.StartHandsFree, g.Update(false, false, false, true, 180));
        Assert.True(g.IsHandsFreeActive);

        // Accidental muscle-memory 2nd tap 150ms later (inside 450ms grace) must NOT kill recording!
        Assert.Equal(TriggerAction.None, g.Update(true, false, false, true, 330));
        Assert.Equal(TriggerAction.None, g.Update(false, false, false, true, 400));
        Assert.True(g.IsHandsFreeActive);

        // Intentional stop tap after grace window (>= 450ms since 180 -> at 700ms) stops cleanly
        Assert.Equal(TriggerAction.None, g.Update(true, false, false, true, 680));
        Assert.Equal(TriggerAction.Stop, g.Update(false, false, false, true, 740));
        Assert.False(g.IsHandsFreeActive);
    }

    [Fact]
    public void AutoLongHoldStartsPushToTalkAndStopsOnRelease()
    {
        var g = new TriggerGesture { Mode = TriggerMode.Auto };
        g.Update(false, false, false, true, 0);

        Assert.Equal(TriggerAction.BeginPendingCapture, g.Update(true, false, false, true, 100));
        Assert.Equal(TriggerAction.None, g.Update(true, false, false, true, 250));
        Assert.Equal(TriggerAction.StartHold, g.Update(true, false, false, true, 360));
        Assert.True(g.IsHolding);

        // Holding for 3 seconds (simulated key repeats) must stay holding
        Assert.Equal(TriggerAction.None, g.Update(true, false, false, true, 1500));
        Assert.Equal(TriggerAction.None, g.Update(true, false, false, true, 3300));
        Assert.Equal(TriggerAction.Stop, g.Update(false, false, false, true, 3400));
        Assert.False(g.IsHolding);
    }

    [Fact]
    public void ChordDuringCandidateAbandonsWithoutStartingOrStealingShortcut()
    {
        var g = new TriggerGesture { Mode = TriggerMode.Auto };
        g.Update(false, false, false, true, 0);

        Assert.Equal(TriggerAction.BeginPendingCapture, g.Update(true, false, false, true, 100));
        // User pressed Ctrl+C
        Assert.Equal(TriggerAction.AbandonPendingCapture, g.Update(true, chord: true, false, true, 140));
        Assert.Equal(TriggerAction.None, g.Update(false, false, false, true, 200));
        Assert.False(g.IsHandsFreeActive);
        Assert.False(g.IsHolding);
    }

    [Fact]
    public void EscapeCancelsActiveHandsFreeSession()
    {
        var g = new TriggerGesture { Mode = TriggerMode.Auto };
        g.Update(false, false, false, true, 0);
        g.Update(true, false, false, true, 100);
        Assert.Equal(TriggerAction.StartHandsFree, g.Update(false, false, false, true, 180));

        Assert.Equal(TriggerAction.Cancel, g.Update(false, false, escapeDown: true, true, 500));
        Assert.False(g.IsHandsFreeActive);
    }

    [Fact]
    public void CoordinatorEnforcesEightSecondDeadlineAndSingleWritePermit()
    {
        var sid = Guid.NewGuid();
        var t1 = SessionCoordinator.Reduce(SessionState.Initial,
            new BeginSessionEvent(sid, 1000, SessionTrigger.Hold, DirectWriteEnabled: true));
        Assert.True(t1.Accepted);
        Assert.Equal(SessionStage.Preparing, t1.State.Stage);

        var t2 = SessionCoordinator.Reduce(t1.State, new CaptureReadyEvent(sid, 1050));
        Assert.Equal(SessionStage.Listening, t2.State.Stage);

        var t3 = SessionCoordinator.Reduce(t2.State, new StopSessionEvent(sid, 3000));
        Assert.Equal(SessionStage.Finalizing, t3.State.Stage);

        // ASR finishes at T0 + 9100ms -> past 9s deadline -> must go to Preview, NEVER auto-deliver!
        var t4 = SessionCoordinator.Reduce(t3.State, new AsrFinalEvent(sid, 12_100, "测试句子", "测试句子。", NeedsPolish: false));
        Assert.Equal(SessionStage.Ended, t4.State.Stage);
        Assert.Equal(DeliveryDisposition.Preview, t4.State.Disposition);
        Assert.Contains("DELIVERY_DEADLINE", t4.State.Reasons);
        Assert.False(t4.State.PermitConsumed);

        // Stale event for finished session is rejected
        var stale = SessionCoordinator.Reduce(t4.State, new PolishCompletedEvent(sid, 12_200, "迟到稿", TextChoice.Polished, false, []));
        Assert.False(stale.Accepted);
        Assert.Equal("StaleSession", stale.RejectReason);
    }

    [Fact]
    public void CoordinatorRespectsDirectWriteToggleOffAndRoutesToPreview()
    {
        var sid = Guid.NewGuid();
        var s = SessionCoordinator.Reduce(SessionState.Initial,
            new BeginSessionEvent(sid, 0, SessionTrigger.HandsFree, DirectWriteEnabled: false)).State;
        s = SessionCoordinator.Reduce(s, new CaptureReadyEvent(sid, 50)).State;
        s = SessionCoordinator.Reduce(s, new StopSessionEvent(sid, 1000)).State;
        var end = SessionCoordinator.Reduce(s, new AsrFinalEvent(sid, 1400, "你好", "你好。", NeedsPolish: false));

        Assert.Equal(SessionStage.Ended, end.State.Stage);
        Assert.Equal(DeliveryDisposition.Preview, end.State.Disposition);
        Assert.Contains("PREVIEW_MODE", end.State.Reasons);
        Assert.False(end.State.PermitConsumed);
    }

    [Fact]
    public void ResultInboxEvictsOldestFifoAndNeverBlocksNewDictation()
    {
        var inbox = new ResultInbox(maxItems: 8, ttl: TimeSpan.FromMinutes(10));
        var t0 = DateTimeOffset.UtcNow;
        var ids = new List<Guid>();
        for (int i = 0; i < 10; i++)
        {
            var id = Guid.NewGuid();
            ids.Add(id);
            bool evicted = inbox.Add(new ResultRecord(id, Guid.NewGuid(), t0.AddSeconds(i), "Codex",
                $"r{i}", $"b{i}", $"f{i}", TextChoice.Polished, DeliveryDisposition.Preview, []), t0.AddSeconds(i));
            Assert.Equal(i >= 8, evicted);
        }

        var list = inbox.List(t0.AddSeconds(11));
        Assert.Equal(8, list.Length);
        Assert.Null(inbox.Get(ids[0], t0.AddSeconds(11)));
        Assert.Null(inbox.Get(ids[1], t0.AddSeconds(11)));
        Assert.NotNull(inbox.Get(ids[9], t0.AddSeconds(11)));
    }
}
