using Keyless.Core;
using Keyless.Core.V2;

namespace Keyless.Tests;

public sealed class V2PipelineAndLearningTests
{
    private sealed class StubLlm(Func<string, string, CancellationToken, Task<string>> handler) : IPlanText
    {
        public int Calls { get; private set; }
        public Task<string> AskAsync(string instructions, string content, CancellationToken ct)
        {
            Calls++;
            return handler(instructions, content, ct);
        }
    }

    [Fact]
    public async Task CleanShortUtteranceSkipsCloudLlmViaFastPath()
    {
        var llm = new StubLlm((_, _, _) => throw new InvalidOperationException("LLM must not be called on fast path"));
        var plan = SpokenDirectiveParser.Parse("打开这个文件。");
        Assert.True(plan.SkipLlmFastPath);

        var outcome = await TextPipelineV2.RunAsync(
            new PolishRequest("打开这个文件。", plan, "打开这个文件。", Scene.Editor, [], [], [], false),
            llm, aiPolishEnabled: true, remainingBudgetMs: 5000, CancellationToken.None);

        Assert.Equal(0, llm.Calls);
        Assert.Equal(TextChoice.Base, outcome.Choice);
        Assert.Contains("FAST_PATH_SKIP", outcome.Reasons);
    }

    [Theory]
    [InlineData("帮我分点")]
    [InlineData("把上一条分成三段")]
    [InlineData("请帮我分析为什么一直超时")]
    [InlineData("这个按钮的文案是另起一行")]
    [InlineData("小陈，你把这份提纲分三段再给我")]
    public void EmptyCommandsAndProtectedMentionsStayContentAndNeverExecute(string spoken)
    {
        var plan = SpokenDirectiveParser.Parse(spoken);
        Assert.Equal(SpokenAction.Default, plan.Action);
        Assert.Equal(spoken, plan.ContentText);
    }

    [Fact]
    public void SpokenNumberingFormatsActualItemsAndHandlesCountMismatchGracefully()
    {
        var p1 = SpokenDirectiveParser.Parse("先改登录，再测注册。刚才这两项编个号");
        Assert.Equal(SpokenAction.NumberList, p1.Action);
        Assert.Equal("1. 先改登录。\n2. 再测注册。", p1.ContentText);
        Assert.False(p1.CountMismatch);

        // D27: asked for 3 items but only spoke 2 -> format actual 2 items, flag COUNT_MISMATCH, never invent 3rd!
        var p2 = SpokenDirectiveParser.Parse("分三条，先备份，然后重启");
        Assert.Equal(SpokenAction.NumberList, p2.Action);
        Assert.True(p2.CountMismatch);
        Assert.Equal(2, p2.ActualCount);
        Assert.Contains("COUNT_MISMATCH", p2.Reasons);
        Assert.DoesNotContain("3.", p2.ContentText);
    }

    [Fact]
    public async Task KeepVerbatimSkipsLlmAndPreservesRawSpeech()
    {
        var llm = new StubLlm((_, _, _) => throw new InvalidOperationException("Should not call LLM"));
        var plan = SpokenDirectiveParser.Parse("下面这句保留原话。呃，我我还没说完");
        Assert.Equal(SpokenAction.KeepVerbatim, plan.Action);

        var res = await TextPipelineV2.RunAsync(
            new PolishRequest("下面这句保留原话。呃，我我还没说完", plan, plan.ContentText, Scene.General, [], [], [], false),
            llm, true, 5000, CancellationToken.None);

        Assert.Equal(0, llm.Calls);
        Assert.Equal("呃，我我还没说完", res.FinalText);
        Assert.Equal(TextChoice.Raw, res.Choice);
    }

    [Fact]
    public void FidelityGuardBlocksChattyPreambleFactDriftNegationFlipAndContextEcho()
    {
        // Clean filler removal (>22% edit distance) MUST PASS!
        Assert.True(FidelityGuard.Evaluate("嗯那个我觉得吧这个方案其实还可以再简单一点", "我觉得这个方案还可以再简单一点。").Accepted);

        // Chatty preamble blocked
        Assert.False(FidelityGuard.Evaluate("明天三点开会", "好的，整理后的内容：明天三点开会。").Accepted);

        // Hard fact / CLI flag tampering blocked
        Assert.False(FidelityGuard.Evaluate("跑一下 dotnet test --no-restore 共 80 题", "跑一下 dotnet test 共 90 题").Accepted);
        Assert.True(FidelityGuard.Evaluate("跑一下 dotnet test --no-restore 共 80 题", "运行一下 dotnet test --no-restore，共 80 题。").Accepted);

        // Negation & stance flip blocked
        Assert.False(FidelityGuard.Evaluate("我完全赞成这个方案", "我完全反对这个方案").Accepted);
        Assert.False(FidelityGuard.Evaluate("这个文件别删除", "这个文件删除").Accepted);
        Assert.False(FidelityGuard.Evaluate("这个可能要延期", "这个一定要延期").Accepted);

        // Context echo blocked
        Assert.False(FidelityGuard.Evaluate("再跑一下测试", "帮我重构登录模块，再跑一下测试",
            recentContextSnippets: ["帮我重构登录模块"]).Accepted);
    }

    [Fact]
    public async Task SlowPolishTimesOutQuicklyAndFallsBackToLocalBase()
    {
        var slow = new StubLlm(async (_, _, ct) =>
        {
            await Task.Delay(5000, ct);
            return "too late";
        });
        var raw = "嗯那个我们今天下午把整个后端重构方案的重点全部对齐一下然后安排开发";
        var plan = SpokenDirectiveParser.Parse(raw);
        var res = await TextPipelineV2.RunAsync(
            new PolishRequest(raw, plan, raw, Scene.General, [], [], [], false),
            slow, true, remainingBudgetMs: 900, CancellationToken.None);

        Assert.Equal(TextChoice.Base, res.Choice);
        Assert.Contains("POLISH_TIMEOUT", res.Reasons);
    }

    [Fact]
    public void AutoLearningDistinguishesPhoneticTechProductSwapAndChineseHomophone()
    {
        var lexicon = new UnifiedLexicon();
        var now = DateTimeOffset.UtcNow;

        // 1. High-confidence phonetic tech: 酷得克斯 -> Codex activates globally on 1st edit!
        Assert.True(lexicon.ObserveExternalEdit(Guid.NewGuid(), "请打开酷得克斯。", "请打开酷得克斯。", "请打开Codex。", "Codex", null, now));
        var wxTerms = lexicon.SelectForCloud("WeChat", null, 50, now);
        Assert.Contains("Codex", wxTerms.StandardTerms);

        // 2. Product swap: 千问 -> DeepSeek, GET -> POST, 3点 -> 4点 MUST NEVER become auto rules!
        for (int i = 0; i < 3; i++)
        {
            Assert.False(lexicon.ObserveExternalEdit(Guid.NewGuid(), "请用千问。", "请用千问。", "请用DeepSeek。", "Codex", null, now));
            Assert.False(lexicon.ObserveExternalEdit(Guid.NewGuid(), "改成 GET。", "改成 GET。", "改成 POST。", "Codex", null, now));
            Assert.False(lexicon.ObserveExternalEdit(Guid.NewGuid(), "下午3点开会。", "下午3点开会。", "下午4点开会。", "Codex", null, now));
        }
        Assert.DoesNotContain("DeepSeek", lexicon.SelectForCloud("Codex", null, 50, now).StandardTerms);

        // 3. Even explicit Remember on DeepSeek saves DeepSeek ONLY, never binds 千问 -> DeepSeek!
        var receipt = lexicon.RememberExplicit("DeepSeek", Guid.NewGuid(), "请用千问。", "请用DeepSeek。", 2, "Codex", null, now);
        Assert.NotNull(receipt);
        Assert.Equal("DeepSeek", receipt.Written);
        Assert.Null(receipt.Heard);
        Assert.Null(receipt.RelationId);

        // 4. Chinese homophone (云洲 -> 云舟): 1st edit = Candidate (NOT in cloud terms!), 2nd independent ResultId = Active (narrow App scope)
        var r1 = Guid.NewGuid();
        Assert.True(lexicon.ObserveExternalEdit(r1, "项目叫云洲。", "项目叫云洲。", "项目叫云舟。", "Codex", null, now));
        Assert.DoesNotContain("云舟", lexicon.SelectForCloud("Codex", null, 50, now).StandardTerms);

        // Same ResultId must not double-vote!
        Assert.False(lexicon.ObserveExternalEdit(r1, "项目叫云洲。", "项目叫云洲。", "项目叫云舟。", "Codex", null, now));
        Assert.DoesNotContain("云舟", lexicon.SelectForCloud("Codex", null, 50, now).StandardTerms);

        // 2nd independent ResultId activates in Codex, NOT in WeChat!
        Assert.True(lexicon.ObserveExternalEdit(Guid.NewGuid(), "今天演示云洲。", "今天演示云洲。", "今天演示云舟。", "Codex", null, now));
        Assert.Contains("云舟", lexicon.SelectForCloud("Codex", null, 50, now).StandardTerms);
        Assert.DoesNotContain("云舟", lexicon.SelectForCloud("WeChat", null, 50, now).StandardTerms);
    }

    [Fact]
    public void SupportsLongIdentifiersPositionAlignmentAndSingleRevertAutoPause()
    {
        var lexicon = new UnifiedLexicon();
        var now = DateTimeOffset.UtcNow;

        // Long 18-char identifier (no 12-char cap!)
        var diff = UnifiedLexicon.ExtractSingleWordDiff("检查 SessionCoordinater 状态", "检查 SessionCoordinator 状态");
        Assert.NotNull(diff);
        Assert.Equal("SessionCoordinator", diff.NewSpan);

        // Duplicate old words in same sentence -> exact positional alignment selects 2nd occurrence
        var r = lexicon.RememberExplicit("Codex", Guid.NewGuid(), "先用酷得克斯，再用酷得克斯。", "先用酷得克斯，再用Codex。", 9, "Codex", null, now);
        Assert.NotNull(r);
        Assert.Equal("酷得克斯", r.Heard);

        // MatchedHintsFor ONLY returns hints present in current raw text (no unrelated error strings leaked!)
        Assert.Single(lexicon.MatchedHintsFor("打开酷得克斯", "Codex", null));
        Assert.Empty(lexicon.MatchedHintsFor("今天天气不错", "Codex", null));

        // Single-revert auto-pause: bad relation 代码 -> Codex paused on 1st revert, while Codex itself stays Active!
        var badRel = lexicon.AddManualRelation("代码", "Codex", alwaysReplace: true);
        var (rewritten, appliedIds) = lexicon.ApplyAlwaysReplace("提交代码", "Codex", null);
        Assert.Equal("提交Codex", rewritten);
        Assert.Contains(badRel.RelationId, appliedIds);

        Assert.True(lexicon.ObserveExternalEdit(Guid.NewGuid(), "提交代码", "提交Codex", "提交代码", "Codex", null, now, appliedIds));
        Assert.Empty(lexicon.MatchedHintsFor("提交代码", "Codex", null));
        Assert.Contains("Codex", lexicon.SelectForCloud("Codex", null, 50, now).StandardTerms);
    }

    [Fact]
    public void D29HotwordPriorityRanksPinnedAndRecent24hFirst()
    {
        var lexicon = new UnifiedLexicon();
        var now = DateTimeOffset.UtcNow;
        var oldTime = now.AddDays(-5);

        lexicon.AddManual("OldTermA", TermScope.Global, "", pinned: false, nowUtc: oldTime);
        lexicon.AddManual("OldTermB", TermScope.Global, "", pinned: false, nowUtc: oldTime);
        lexicon.AddManual("PinnedCore", TermScope.Global, "", pinned: true, nowUtc: oldTime);
        lexicon.RememberExplicit("FreshTerm", null, null, null, null, "Codex", null, now.AddMinutes(-5));

        var budget = lexicon.SelectForCloud("Codex", null, maxCapacity: 2, now);
        Assert.Equal(4, budget.TotalEligible);
        Assert.Equal(2, budget.AttachedCount);
        Assert.Equal(2, budget.TruncatedCount);
        Assert.Equal(["PinnedCore", "FreshTerm"], budget.StandardTerms);
    }

    [Fact]
    public void HistoryDeleteBlocksLateCallbackAndSameTitleWithoutConversationIdDegradesToTermsOnly()
    {
        var lexicon = new UnifiedLexicon();
        var history = new HistoryStore();
        var resolver = new ContextResolver();
        var now = DateTimeOffset.UtcNow;

        lexicon.AddManual("Keyless", TermScope.Global, "", nowUtc: now);

        // Save 1st Chinese candidate + history entry, then delete history -> candidate evidence & late callback MUST be rejected!
        var deletedId = Guid.NewGuid();
        int gen = history.ClearGeneration;
        history.Record(new Keyless.Core.V2.HistoryEntry(deletedId, Guid.NewGuid(), now, "Codex", "后端重构", "conv-1",
            "项目叫云洲", "项目叫云洲。", null, TextChoice.Base, DeliveryDisposition.Confirmed), now);
        lexicon.ObserveExternalEdit(deletedId, "项目叫云洲", "项目叫云洲。", "项目叫云舟。", "Codex", null, now);

        Assert.True(history.Delete(deletedId, lexicon));
        Assert.False(history.TryAttachObservedUpdate(deletedId, gen, "项目叫云舟。", false));
        Assert.DoesNotContain(lexicon.Snapshot().Terms, t => t.Written == "云舟");

        // Confirmed entry in conv-1
        var keptId = Guid.NewGuid();
        history.Record(new Keyless.Core.V2.HistoryEntry(keptId, Guid.NewGuid(), now, "Codex", "后端重构", "conv-1",
            "检查 Keyless 状态", "检查 Keyless 状态。", null, TextChoice.Polished, DeliveryDisposition.Confirmed), now);

        // First call establishes conv-1
        var c1 = resolver.Resolve(ContextLevel.TermsAndSessionBody, new("Codex", 100, "后端重构", "conv-1"), null, lexicon, history, 50, now.AddSeconds(5));
        // Second call in SAME conv-1 gets body snippet!
        var c2 = resolver.Resolve(ContextLevel.TermsAndSessionBody, new("Codex", 100, "后端重构", "conv-1"), null, lexicon, history, 50, now.AddSeconds(10));
        Assert.True(c2.UsedSessionBody);
        Assert.Single(c2.BodySnippets);

        // Switching to ANOTHER Codex task with the SAME window title "后端重构" (conv-2 or unknown null ID) MUST drop body!
        var c3 = resolver.Resolve(ContextLevel.TermsAndSessionBody, new("Codex", 100, "后端重构", "conv-2"), null, lexicon, history, 50, now.AddSeconds(20));
        Assert.False(c3.UsedSessionBody);
        Assert.Empty(c3.BodySnippets);
        Assert.Contains("Keyless", c3.StandardTerms);

        var c4 = resolver.Resolve(ContextLevel.TermsAndSessionBody, new("Codex", 100, "后端重构", null), null, lexicon, history, 50, now.AddSeconds(25));
        Assert.False(c4.UsedSessionBody);
        Assert.Empty(c4.BodySnippets);
    }
}
