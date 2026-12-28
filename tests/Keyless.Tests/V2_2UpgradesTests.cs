using Keyless.Core;
using Keyless.Core.V2;
using HistoryEntry = Keyless.Core.V2.HistoryEntry;

namespace Keyless.Tests;

public sealed class V2_2UpgradesTests
{
    private sealed class CapturingPlan(Func<string, string, string> responder) : IPlanText
    {
        public string LastInstructions { get; private set; } = "";
        public string LastBody { get; private set; } = "";

        public Task<string> AskAsync(string instructions, string content, CancellationToken ct)
        {
            LastInstructions = instructions;
            LastBody = content;
            return Task.FromResult(responder(instructions, content));
        }
    }

    [Fact]
    public void MultiAppSwitchingKeepsIndependentLruSlotsAndEvictsDeadWindowsFirst()
    {
        var lexicon = new UnifiedLexicon();
        var history = new HistoryStore();
        var resolver = new ContextResolver();
        var t0 = DateTimeOffset.UtcNow;

        var codexCtx = WindowContextExtractor.Analyze("Codex", "Keyless Refactor - SessionCoordinator.cs", (nint)1001);
        var wechatCtx = WindowContextExtractor.Analyze("WeChat", "张三", (nint)2002);

        // 1. Dictate in Codex
        var e1 = new HistoryEntry(Guid.NewGuid(), Guid.NewGuid(), t0, codexCtx.AppName, codexCtx.WindowTitle, null,
            "先检查 SessionCoordinator 状态机", "先检查 SessionCoordinator 状态机。", null,
            TextChoice.Polished, DeliveryDisposition.Confirmed, SessionKey: codexCtx.SessionKey);
        history.Record(e1, t0);
        resolver.RecordCompletedTurn(codexCtx, e1, t0);

        // 2. Switch to WeChat standalone window and dictate
        var e2 = new HistoryEntry(Guid.NewGuid(), Guid.NewGuid(), t0.AddSeconds(20), wechatCtx.AppName, wechatCtx.WindowTitle, null,
            "好的收到晚上一起吃饭", "好的收到，晚上一起吃饭", null,
            TextChoice.Polished, DeliveryDisposition.Confirmed, SessionKey: wechatCtx.SessionKey);
        history.Record(e2, t0.AddSeconds(20));
        resolver.RecordCompletedTurn(wechatCtx, e2, t0.AddSeconds(20));

        // 3. Switch BACK to Codex -> Codex slot MUST remain intact and NEVER leak WeChat text!
        var backToCodex = resolver.ResolveForWindow(ContextLevel.TermsAndSessionBody, codexCtx, lexicon, history, 50, t0.AddMinutes(2));
        Assert.True(backToCodex.UsedSessionBody);
        Assert.False(backToCodex.IsFarSessionReference);
        Assert.Single(backToCodex.BodySnippets);
        Assert.Contains("SessionCoordinator", backToCodex.BodySnippets[0]);
        Assert.DoesNotContain("吃饭", backToCodex.BodySnippets[0]);

        // 4. Deleting history entry immediately scrubs all LRU slots
        Assert.True(history.Delete(e1.ResultId, lexicon, resolver));
        var afterDelete = resolver.ResolveForWindow(ContextLevel.TermsAndSessionBody, codexCtx, lexicon, history, 50, t0.AddMinutes(3));
        Assert.False(afterDelete.UsedSessionBody);
        Assert.Empty(afterDelete.BodySnippets);

        // 5. LRU cap at 32 slots, evicting dead windows before alive windows
        var deadSet = new HashSet<nint> { (nint)5001, (nint)5002 };
        for (int i = 1; i <= 35; i++)
        {
            nint hwnd = (nint)(5000 + i);
            var ctx = WindowContextExtractor.Analyze("Code", $"File{i}.cs - Repo{i} - Visual Studio Code", hwnd);
            var entry = new HistoryEntry(Guid.NewGuid(), Guid.NewGuid(), t0.AddMinutes(i), ctx.AppName, ctx.WindowTitle, null,
                $"记录{i}", $"记录{i}。", null, TextChoice.Base, DeliveryDisposition.Confirmed, SessionKey: ctx.SessionKey);
            resolver.RecordCompletedTurn(ctx, entry, t0.AddMinutes(i), h => !deadSet.Contains(h));
        }
        Assert.Equal(ContextResolver.MaxActiveSlots, resolver.ActiveSlotCount);
    }

    [Fact]
    public void CodexThreeHourRunColdBackfillsAsFarReferenceWhileWeakWeChatHubExpiresInThreeMinutes()
    {
        var lexicon = new UnifiedLexicon();
        var history = new HistoryStore();
        var t0 = DateTimeOffset.UtcNow;

        // Strong anchor: Codex task window
        var codexCtx = WindowContextExtractor.Analyze("Codex", "Keyless v2.2 Backend Architecture", (nint)1001);
        Assert.Equal(AnchorStrength.Strong, codexCtx.AnchorStrength);
        var codexEntry = new HistoryEntry(Guid.NewGuid(), Guid.NewGuid(), t0, codexCtx.AppName, codexCtx.WindowTitle, null,
            "先完成 LocalVad 静音裁切", "先完成 LocalVad 静音裁切。", null,
            TextChoice.Polished, DeliveryDisposition.Confirmed, SessionKey: codexCtx.SessionKey);
        history.Record(codexEntry, t0);

        // Simulate 3 hours later on a cold ContextResolver (app restart or evicted hot slot)
        var coldResolver = new ContextResolver();
        var threeHoursLater = coldResolver.ResolveForWindow(
            ContextLevel.TermsAndSessionBody, codexCtx, lexicon, history, 50, t0.AddHours(3));
        Assert.True(threeHoursLater.UsedSessionBody);
        Assert.True(threeHoursLater.IsFarSessionReference);
        Assert.Equal("CONTEXT_FAR_SESSION_REF", threeHoursLater.ReasonCode);
        Assert.Single(threeHoursLater.BodySnippets);

        // Weak anchor: WeChat main hub window ("微信")
        var hubCtx = WindowContextExtractor.Analyze("WeChat", "微信", (nint)2001);
        Assert.Equal(AnchorStrength.Weak, hubCtx.AnchorStrength);
        var hubEntry = new HistoryEntry(Guid.NewGuid(), Guid.NewGuid(), t0, hubCtx.AppName, hubCtx.WindowTitle, null,
            "待会发你方案", "待会发你方案", null,
            TextChoice.Base, DeliveryDisposition.Confirmed, SessionKey: hubCtx.SessionKey);
        history.Record(hubEntry, t0);

        // After 4 minutes (> 3m weak window), weak hub MUST degrade strictly to TermsOnly!
        var hubAfter4Min = coldResolver.ResolveForWindow(
            ContextLevel.TermsAndSessionBody, hubCtx, lexicon, history, 50, t0.AddMinutes(4));
        Assert.False(hubAfter4Min.UsedSessionBody);
        Assert.Empty(hubAfter4Min.BodySnippets);
    }

    [Fact]
    public void WindowContextExtractorDetectsSixAutomaticScenesBrowserPagesAndL1TitleTermsWithHashedPrivacy()
    {
        var chat = WindowContextExtractor.Analyze("WeChat", "王小明", (nint)1);
        Assert.Equal(ToneScene.InstantChat, chat.ToneScene);
        Assert.Equal(AnchorStrength.Strong, chat.AnchorStrength);
        Assert.DoesNotContain("王小明", chat.SessionKey); // Contact name hashed locally, never raw!

        var ide = WindowContextExtractor.Analyze("Code", "SessionCoordinator.cs - keyless - Visual Studio Code", (nint)2);
        Assert.Equal(ToneScene.AiCodingPrompt, ide.ToneScene);
        Assert.Equal("keyless", ide.ProjectName);
        Assert.Contains("SessionCoordinator", ide.TitleTerms);
        Assert.Contains("keyless", ide.TitleTerms);
        Assert.DoesNotContain("Visual", ide.TitleTerms);

        var gmail = WindowContextExtractor.Analyze("msedge", "收件箱 - Gmail - Microsoft Edge", (nint)3);
        Assert.Equal(ToneScene.FormalEmail, gmail.ToneScene);

        var github = WindowContextExtractor.Analyze("chrome", "Pull Request #42 · proppro/keyless · GitHub - Google Chrome", (nint)4);
        Assert.Equal(ToneScene.AiCodingPrompt, github.ToneScene);
        Assert.Contains("GitHub", github.TitleTerms);

        var docs = WindowContextExtractor.Analyze("msedge", "项目方案 - 飞书文档 - Microsoft Edge", (nint)5);
        Assert.Equal(ToneScene.DocumentNotes, docs.ToneScene);

        var search = WindowContextExtractor.Analyze("msedge", "新标签页 - Microsoft Edge", (nint)6);
        Assert.Equal(ToneScene.ShortSearch, search.ToneScene);
        Assert.Equal(AnchorStrength.Weak, search.AnchorStrength);
    }

    [Fact]
    public void StyleAndHistoryMinerLearnsSAndATierSafelyWhileBlockingCTierTypoPollution()
    {
        var history = new HistoryStore();
        var miner = new StyleAndHistoryMiner();
        var now = DateTimeOffset.UtcNow;

        // S-tier: 3 times user deleted trailing '。' in WeChat and kept idiom "对齐一下"
        for (int i = 0; i < 3; i++)
        {
            history.Record(new HistoryEntry(Guid.NewGuid(), Guid.NewGuid(), now.AddMinutes(-10 + i),
                "WeChat", "产品群", null,
                "明天上午对齐一下方案。", "明天上午对齐一下方案。", "明天上午对齐一下方案",
                TextChoice.Polished, DeliveryDisposition.Confirmed), now);
        }

        // A-tier consensus in Codex: "SessionCoordinator" appears 3 times across 3 distinct sessions
        for (int i = 0; i < 3; i++)
        {
            history.Record(new HistoryEntry(Guid.NewGuid(), Guid.NewGuid(), now.AddHours(-i),
                "Codex", "keyless", null,
                "优化 SessionCoordinator 状态流转", "优化 SessionCoordinator 状态流转。", null,
                TextChoice.Polished, DeliveryDisposition.Confirmed), now);
        }

        // C-tier isolated singleton typo in Codex (appears only once) -> MUST NOT be promoted!
        history.Record(new HistoryEntry(Guid.NewGuid(), Guid.NewGuid(), now.AddMinutes(-1),
            "Codex", "keyless", null,
            "看看 ZzzRandomTypoXyz 问题", "看看 ZzzRandomTypoXyz 问题。", null,
            TextChoice.Base, DeliveryDisposition.Confirmed), now);

        miner.RefreshFromHistory(history, now);

        var chatProfile = miner.GetProfile(ToneScene.InstantChat);
        Assert.True(chatProfile.PreferOmitPeriod);
        Assert.Contains("对齐一下", chatProfile.ProtectedIdioms!);

        var (hint, idioms) = miner.BuildPromptGuidance(ToneScene.InstantChat);
        Assert.NotNull(hint);
        Assert.True(hint.Length <= StyleAndHistoryMiner.MaxPromptHintChars);
        Assert.Contains("对齐一下", idioms);

        var consensus = miner.MineAppConsensusTerms(history, "Codex", now);
        Assert.Contains(consensus, c => c.Term == "SessionCoordinator");
        Assert.DoesNotContain(consensus, c => c.Term == "ZzzRandomTypoXyz");

        // Lock & forget controls
        var habits = miner.ListLearnedHabits();
        Assert.NotEmpty(habits);
        Assert.True(miner.ToggleLockHabit("InstantChat:period"));
        Assert.True(miner.ForgetHabit("InstantChat:period"));
        Assert.Null(miner.GetProfile(ToneScene.InstantChat).PreferOmitPeriod);
    }

    [Fact]
    public async Task LocalVadTrimsTrailingSilenceAndBlocksEmptyAmbientTaps()
    {
        float[] SilentFrame() => new float[320]; // 20ms @ 16kHz pure zero
        float[] SpeechFrame()
        {
            var f = new float[320];
            for (int i = 0; i < f.Length; i++)
                f[i] = (float)(0.08 * Math.Sin(i * 0.4));
            return f;
        }

        // 1. Pure silence batch -> HasSpeech == false
        var emptyFrames = Enumerable.Range(0, 15).Select(_ => SilentFrame()).ToArray();
        var (emptyTrimmed, hasSpeechEmpty, _) = LocalVad.TrimTrailingSilence(emptyFrames);
        Assert.False(hasSpeechEmpty);
        Assert.Empty(emptyTrimmed);

        // 2. Speech + 25 silent tail frames -> keeps 6 tail frames (120ms), drops 19 (~380ms)
        var mixed = new List<float[]>();
        for (int i = 0; i < 10; i++) mixed.Add(SpeechFrame());
        for (int i = 0; i < 25; i++) mixed.Add(SilentFrame());
        var (trimmed, hasSpeech, dropped) = LocalVad.TrimTrailingSilence(mixed, keepTailFrames: 6);
        Assert.True(hasSpeech);
        Assert.Equal(16, trimmed.Length);
        Assert.Equal(19, dropped);

        // 3. Streaming filter drops buffered trailing silence cleanly
        async IAsyncEnumerable<float[]> Source()
        {
            foreach (var f in mixed)
            {
                await Task.Yield();
                yield return f;
            }
        }
        var filter = new LocalVad.StreamFilter(keepTailFrames: 6, maxHeldSilentFrames: 20);
        int yielded = 0;
        await foreach (var _ in filter.FilterAsync(Source())) yielded++;
        Assert.True(filter.HasSpeech);
        Assert.True(filter.DroppedTailFrames >= 15);
        Assert.True(yielded < mixed.Count);
    }

    [Fact]
    public async Task SelfCorrectionPassesFidelityGuardWhileHallucinatedNumberIsRejectedAndFarReferenceIsLabeled()
    {
        // Self-correction: "明天3点，不对，改4点开会" -> "明天4点开会。" MUST pass FidelityGuard!
        var goodVerdict = FidelityGuard.Evaluate("明天3点，不对，改4点开会", "明天4点开会。");
        Assert.True(goodVerdict.Accepted);

        // Hallucinated number ("5点" never spoken) MUST still be rejected!
        var badVerdict = FidelityGuard.Evaluate("明天3点，不对，改4点开会", "明天5点开会。");
        Assert.False(badVerdict.Accepted);

        // TextPipelineV2 labels far-session reference + injects toneRule + preserveIdioms
        var llm = new CapturingPlan((_, _) => "明天4点开会，辛苦大家对齐一下");
        var plan = SpokenDirectiveParser.Parse("明天3点，不对，改4点开会，辛苦大家对齐一下");
        var outcome = await TextPipelineV2.RunAsync(
            new PolishRequest(
                RawText: "明天3点，不对，改4点开会，辛苦大家对齐一下",
                Plan: plan,
                BaseText: "明天3点，不对，改4点开会，辛苦大家对齐一下。",
                Scene: Scene.Chat,
                StandardTerms: ["Keyless"],
                MatchedLocalHints: [],
                RecentContextSnippets: ["上午先确认了排期"],
                OmitEndingPeriod: true,
                ToneScene: ToneScene.InstantChat,
                IsFarSessionReference: true,
                StyleHint: "单句末省略句号",
                PreserveIdioms: ["辛苦", "对齐一下"]),
            llm: llm,
            aiPolishEnabled: true,
            remainingBudgetMs: 4000,
            ct: CancellationToken.None);

        Assert.Equal(TextChoice.Polished, outcome.Choice);
        Assert.Equal("明天4点开会，辛苦大家对齐一下", outcome.FinalText);
        Assert.Contains("farSessionReference", llm.LastBody);
        Assert.Contains("InstantChat", llm.LastBody);
        Assert.Contains("对齐一下", llm.LastBody);
        Assert.Contains("明天四点开会", llm.LastBody); // self_correction Few-Shot dynamically injected!
    }
}
