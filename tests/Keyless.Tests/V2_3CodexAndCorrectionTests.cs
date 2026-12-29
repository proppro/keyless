using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Keyless.Core;
using Keyless.Core.V2;

namespace Keyless.Tests;

public sealed class V2_3CodexAndCorrectionTests
{
    private sealed class MockTransport(Func<HttpRequestMessage, Task<HttpResponseMessage>> handler) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) => handler(request);
    }

    private sealed class CapturingLlm(Func<string, string, string> responder) : IPlanText
    {
        public string LastBody { get; private set; } = "";
        public Task<string> AskAsync(string instructions, string content, CancellationToken ct)
        {
            LastBody = content;
            return Task.FromResult(responder(instructions, content));
        }
    }

    private static HttpResponseMessage CompletedSse(string text) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(
            $"data: {{\"type\":\"response.completed\",\"response\":{{\"status\":\"completed\",\"output\":[{{\"type\":\"message\",\"content\":[{{\"type\":\"output_text\",\"text\":\"{text}\"}}]}}]}}}}\n")
    };

    [Fact]
    public async Task ChatPlanSendsLowReasoningEffortAndCachesHttp400FallbackForLegacyModels()
    {
        var reasoningEfforts = new List<string?>();
        using var http = new HttpClient(new MockTransport(async req =>
        {
            var body = await req.Content!.ReadFromJsonAsync<JsonElement>();
            string? effort = body.TryGetProperty("reasoning", out var r) && r.TryGetProperty("effort", out var e)
                ? e.GetString()
                : null;
            reasoningEfforts.Add(effort);

            string model = body.GetProperty("model").GetString()!;
            if (model == "gpt-legacy" && effort != null)
                return new(HttpStatusCode.BadRequest) { Content = new StringContent("{\"error\":\"reasoning unsupported\"}") };

            return CompletedSse("整理完成。");
        }));

        // 1. Modern Codex model defaults to reasoning.effort = "low", and supports switching to "medium" / "high"
        var codexAccount = new PlanAccount
        {
            ClientId = "c1", Subject = "s1", Access = "tok",
            Scopes = PlanLogin.Permission, Expires = DateTimeOffset.UtcNow.AddHours(1),
            Model = "gpt-6-luna"
        };
        var codexPlan = new ChatPlan(new() { Accounts = [codexAccount], ActiveId = "c1" }, _ => { }, http);
        Assert.Equal("low", codexPlan.ReasoningEffort);
        Assert.Equal("整理完成。", await codexPlan.AskAsync("sys", "hello", CancellationToken.None));
        codexPlan.ReasoningEffort = "medium";
        Assert.Equal("整理完成。", await codexPlan.AskAsync("sys", "hello2", CancellationToken.None));
        codexPlan.ReasoningEffort = "high";
        Assert.Equal("整理完成。", await codexPlan.AskAsync("sys", "hello3", CancellationToken.None));
        codexPlan.ReasoningEffort = "invalid";
        Assert.Equal("low", codexPlan.ReasoningEffort);
        Assert.Equal(["low", "medium", "high"], reasoningEfforts);

        // 2. Legacy model rejecting reasoning with HTTP 400 falls back once and caches for future turns
        reasoningEfforts.Clear();
        var legacyAccount = new PlanAccount
        {
            ClientId = "c2", Subject = "s2", Access = "tok",
            Scopes = PlanLogin.Permission, Expires = DateTimeOffset.UtcNow.AddHours(1),
            Model = "gpt-legacy"
        };
        var legacyPlan = new ChatPlan(new() { Accounts = [legacyAccount], ActiveId = "c2" }, _ => { }, http);
        Assert.Equal("整理完成。", await legacyPlan.AskAsync("sys", "turn1", CancellationToken.None));
        Assert.Equal("整理完成。", await legacyPlan.AskAsync("sys", "turn2", CancellationToken.None));
        Assert.Equal(["low", null, null], reasoningEfforts);

        // 3. Default model picker prefers fast mini/nano/instant variants when available
        Assert.Equal("gpt-5-codex-mini", ChatPlan.PreferredDefaultModel(["gpt-5.3-codex", "gpt-5-codex-mini", "gpt-5"]));
        Assert.Equal("gpt-5.3-codex", ChatPlan.PreferredDefaultModel(["gpt-5.3-codex", "gpt-5"]));
    }

    [Fact]
    public void PhoneticMatcherAllowsProductHomophonesWhileBlockingProductAndNumberSwaps()
    {
        // Phonetic mishearings INTO known products MUST be allowed as ChineseHomophone / HighConfidencePhoneticTech
        Assert.Equal(EditClassification.ChineseHomophone, PhoneticMatcher.Classify("千万", "千问"));
        Assert.Equal(EditClassification.ChineseHomophone, PhoneticMatcher.Classify("斗包", "豆包"));
        Assert.Equal(EditClassification.ChineseHomophone, PhoneticMatcher.Classify("飞鼠", "飞书"));
        Assert.Equal(EditClassification.HighConfidencePhoneticTech, PhoneticMatcher.Classify("酷得克斯", "Codex"));

        // Two-sided product swaps, HTTP/polarity tokens, and number/time edits MUST stay strictly Rejected!
        Assert.Equal(EditClassification.Rejected, PhoneticMatcher.Classify("千问", "DeepSeek"));
        Assert.Equal(EditClassification.Rejected, PhoneticMatcher.Classify("豆包", "千问"));
        Assert.Equal(EditClassification.Rejected, PhoneticMatcher.Classify("GET", "POST"));
        Assert.Equal(EditClassification.Rejected, PhoneticMatcher.Classify("3点", "4点"));
        Assert.Equal(EditClassification.Rejected, PhoneticMatcher.Classify("五百", "五千"));
        Assert.Equal(EditClassification.Rejected, PhoneticMatcher.Classify("一千万", "千问"));
    }

    [Fact]
    public void ContextualQianwanToQianwenFiresOnlyInAiContextAndNeverTouchesLiteralOrNumbers()
    {
        var lexicon = new UnifiedLexicon();

        // Positive AI/model contexts -> soft hint 千万 -> 千问 fires!
        Assert.Contains(lexicon.MatchedHintsFor("豆包和千万哪个好", "Codex", null), h => h is { Heard: "千万", Written: "千问" });
        Assert.Contains(lexicon.MatchedHintsFor("阿里的千万模型", "Codex", null), h => h is { Heard: "千万", Written: "千问" });
        Assert.Contains(lexicon.MatchedHintsFor("识别模型豆包和千万，我感觉识别的也不是很准。", "Codex", null), h => h is { Heard: "千万", Written: "千问" });

        // Cross-turn recent context cue -> fires!
        Assert.Contains(
            lexicon.MatchedHintsFor("千万效果怎么样", "Codex", null, ["我们对比一下豆包和阿里语音模型"]),
            h => h is { Heard: "千万", Written: "千问" });

        // Negative literal & numeric contexts -> MUST NEVER fire!
        Assert.Empty(lexicon.MatchedHintsFor("千万不要删除文件", "Codex", null));
        Assert.Empty(lexicon.MatchedHintsFor("这个项目价值一千万", "Codex", null));
        Assert.Empty(lexicon.MatchedHintsFor("千万别忘了提交代码", "Codex", null, ["我们正在测试豆包模型"]));
        Assert.Empty(lexicon.MatchedHintsFor("预算大概两千万左右", "Codex", null, ["AI模型预算"]));

        // Even after explicitly learning 千万 -> 千问, guarded literal contexts remain protected!
        lexicon.AddManualRelation("千万", "千问", alwaysReplace: false, TermScope.App, "Codex");
        Assert.Empty(lexicon.MatchedHintsFor("千万不要删除文件", "Codex", null));
        Assert.Empty(lexicon.MatchedHintsFor("这个项目价值一千万", "Codex", null));

        // Explicitly ignoring "千问" suppresses the built-in contextual hint too
        lexicon.IgnoreTerm("千问");
        Assert.Empty(lexicon.MatchedHintsFor("豆包和千万哪个好", "Codex", null));
    }

    [Fact]
    public void WiderTextboxPositionalAlignmentFindsEditedOldWordInsideSurroundingChatDraft()
    {
        string orig = "识别模型豆包和千万，我感觉识别的也不是很准。";
        string observed = "上一轮的草稿内容。\n识别模型豆包和千问，我感觉识别的也不是很准。\n后面还有一行";
        int selStart = observed.IndexOf("千问", StringComparison.Ordinal);

        string? old = UnifiedLexicon.AlignOldWordByPosition(orig, observed, "千问", selStart);
        Assert.Equal("千万", old);
        Assert.True(PhoneticMatcher.CanBindExplicitRelation("千万", "千问"));
    }

    [Fact]
    public async Task SlimPayloadSeventyFiveUnitParagraphsAndLocalFillerCleanupWorkCleanly()
    {
        // 1. Natural paragraphs now unlock at >= 75 visible units (down from 150)
        string eightyUnits = "今天上午我们先把后端语音识别的延迟问题彻底梳理清楚，确认每一步耗时到底卡在哪里，然后再把大模型润色的推理参数和超时策略全部调优，确保在常用开发场景里能快速稳定地返回清晰的中文标点和通顺表达。";
        var longPlan = SpokenDirectiveParser.Parse(eightyUnits);
        Assert.True(SpokenDirectiveParser.VisibleUnits(eightyUnits) >= 75);
        Assert.True(longPlan.AllowNaturalParagraphs);

        // 2. Normal turn omits redundant few-shot examples to cut Codex TTFT tokens
        var llm = new CapturingLlm((_, _) => "豆包和千问这两个识别模型，我感觉识别得都不太准。");
        string raw = "识别模型豆包和千万，我感觉识别的也不是很准。";
        var plan = SpokenDirectiveParser.Parse(raw, hasUnresolvedCandidateTerm: true);
        var outcome = await TextPipelineV2.RunAsync(
            new PolishRequest(raw, plan, raw, Scene.Editor, [], [new MatchedHint("千万", "千问")], [], false, ToneScene.AiCodingPrompt),
            llm, aiPolishEnabled: true, remainingBudgetMs: 6000, CancellationToken.None);
        Assert.Equal(TextChoice.Polished, outcome.Choice);
        Assert.DoesNotContain("\"examples\"", llm.LastBody);
        Assert.Contains("千问", llm.LastBody);

        // 3. Heavy filler removal on short sentence passes FidelityGuard without false truncation
        Assert.True(FidelityGuard.Evaluate("嗯，呃，那个，就是说，我觉得行", "我觉得行。").Accepted);

        // 4. Local SpokenText.Clean handles mid-sentence fillers conservatively without harming valid sentences
        Assert.Equal("今天下午，我们先把接口对齐一下。", SpokenText.Clean("今天下午，就是说，然后呢，我们先把接口对齐一下。"));
        Assert.Equal("嗯。", SpokenText.Clean("嗯。"));
        Assert.Equal("我想，那个文件别删。", SpokenText.Clean("我想，那个文件别删。"));
    }

    [Fact]
    public void DoubaoEnablesNativeSemanticSmoothingAndVadPreservesSoftTrailingSpeech()
    {
        var prefs = new Preferences { SharedNames = ["Keyless"] };
        using var natural = JsonDocument.Parse(DoubaoSpeech.Configuration(prefs, WritingStyle.Natural));
        Assert.True(natural.RootElement.GetProperty("request").GetProperty("enable_ddc").GetBoolean());

        using var verbatim = JsonDocument.Parse(DoubaoSpeech.Configuration(prefs, WritingStyle.Verbatim));
        Assert.False(verbatim.RootElement.GetProperty("request").GetProperty("enable_ddc").GetBoolean());

        // Soft speech frame (RMS ~0.0045f) must be detected as speech and not clipped
        var softFrame = new float[320];
        for (int i = 0; i < softFrame.Length; i++)
            softFrame[i] = (float)(0.0064 * Math.Sin(i * 0.4));
        Assert.True(LocalVad.IsSpeechFrame(softFrame));
        Assert.Equal(10, LocalVad.DefaultKeepTailFrames);
    }

    [Fact]
    public async Task LocalFallbackPolisherHandlesSelfCorrectionFillersContextualHintsQuestionsAndParagraphsWithZeroModel()
    {
        // 1. Local self-correction (numbers & action clauses) while protecting contrast statements
        Assert.Equal("明天四点开会。", LocalFallbackPolisher.Polish("明天三点，不对，改四点开会。"));
        Assert.Equal("先备份。", LocalFallbackPolisher.Polish("先删掉，不对，先备份。"));
        Assert.Equal("这个配置千万别删，不是改成五百，是五千。",
            LocalFallbackPolisher.Polish("这个配置千万别删，不是改成五百，是五千。"));

        // 2. Deep oral filler cleanup + quote/standalone protection
        Assert.Equal("今天下午，我们先把接口对齐一下。",
            LocalFallbackPolisher.Polish("嗯，那个，就是说，今天下午，然后呢，我们先把接口对齐一下，对吧。"));
        Assert.Equal("嗯。", LocalFallbackPolisher.Polish("嗯。"));
        Assert.Equal("我想，那个文件别删。", LocalFallbackPolisher.Polish("我想，那个文件别删。"));
        Assert.Equal("我说的是“嗯，那个试试”。", LocalFallbackPolisher.Polish("我说的是“嗯，那个试试”。"));

        // 3. Offline / LLM-timeout fallback STILL fixes contextual 千万 -> 千问 AND spoken question mark!
        var lexicon = new UnifiedLexicon();
        string spoken = "豆包和千万哪个好。";
        var hints = lexicon.MatchedHintsFor(spoken, "Codex", null);
        var plan = SpokenDirectiveParser.Parse(spoken, hasUnresolvedCandidateTerm: hints.Length > 0);
        var offlineOutcome = await TextPipelineV2.RunAsync(
            new PolishRequest(spoken, plan, spoken, Scene.Editor, [], hints, [], false, ToneScene.AiCodingPrompt),
            llm: null, aiPolishEnabled: true, remainingBudgetMs: 5000, CancellationToken.None);
        Assert.Equal(TextChoice.Base, offlineOutcome.Choice);
        Assert.Equal("豆包和千问哪个好？", offlineOutcome.FinalText);

        // Literal "千万不要" stays untouched even offline!
        string safeSpoken = "千万不要删除文件。";
        var safeHints = lexicon.MatchedHintsFor(safeSpoken, "Codex", null);
        Assert.Empty(safeHints);
        Assert.Equal("千万不要删除文件。", LocalFallbackPolisher.Polish(safeSpoken, safeHints));

        // 4. Natural local paragraphing on long multi-topic utterance
        string longTalk = "今天上午我们先把后端语音识别的延迟问题彻底梳理清楚，确认每一步耗时到底卡在哪里。另外下周我们要开始推进新版前端页面的联调，把侧边栏历史和词典交互一起接通。";
        string paragraphed = LocalFallbackPolisher.Polish(longTalk, allowNaturalParagraphs: true);
        Assert.Contains("\n\n另外", paragraphed);
    }

    [Fact]
    public void LegacyNotesMigrationPreservesD30LocalOnlyAndExportsUnclassified()
    {
        var lexicon = new UnifiedLexicon();
        var now = DateTimeOffset.UtcNow;
        PersonalNote[] legacy =
        [
            new("专名", "Antigravity", "Antigravity"),
            new("纠错", "吉米妮", "Gemini"),
            new("风格", "表达习惯", "尽量简洁直接不要客套")
        ];

        var (migrated, unclassified) = lexicon.MigrateLegacyNotes(legacy, localOnly: true, now);
        Assert.Equal(2, migrated);
        Assert.Single(unclassified);
        Assert.Equal("风格", unclassified[0].Kind);
        Assert.Equal(2, lexicon.LocalOnlyTermCount());

        // D30: LocalOnly migrated terms must NOT leak to cloud before user clicks one-click enable
        var cloudBefore = lexicon.SelectForCloud("Codex", null, 50, now);
        Assert.DoesNotContain("Antigravity", cloudBefore.StandardTerms);
        Assert.DoesNotContain("Gemini", cloudBefore.StandardTerms);

        // One-click cloud enable upgrades them cleanly
        int enabled = lexicon.EnableMigratedTermsForCloud();
        Assert.Equal(2, enabled);
        Assert.Equal(0, lexicon.LocalOnlyTermCount());
        var cloudAfter = lexicon.SelectForCloud("Codex", null, 50, now);
        Assert.Contains("Antigravity", cloudAfter.StandardTerms);
        Assert.Contains("Gemini", cloudAfter.StandardTerms);
    }

    [Fact]
    public void SlowBurnHistoryMinerPromotesRepeatedCorrectionsWithoutSwappingProducts()
    {
        var now = DateTimeOffset.UtcNow;
        var history = new HistoryStore();
        var lexicon = new UnifiedLexicon();
        var miner = new StyleAndHistoryMiner();

        // Two distinct turns correcting a Chinese phonetic mishearing -> technical term
        var r1 = Guid.NewGuid();
        var r2 = Guid.NewGuid();
        history.Record(new Keyless.Core.V2.HistoryEntry(r1, Guid.NewGuid(), now.AddHours(-2), "Codex", "Codex", null,
            "请打开云洲项目。", "请打开云洲项目。", "请打开云舟项目。", TextChoice.Base, DeliveryDisposition.Confirmed), now);
        history.Record(new Keyless.Core.V2.HistoryEntry(r2, Guid.NewGuid(), now.AddHours(-1), "Codex", "Codex", null,
            "看看云洲的接口。", "看看云洲的接口。", "看看云舟的接口。", TextChoice.Base, DeliveryDisposition.Confirmed), now);

        // Two distinct turns swapping two valid product names -> MUST NOT create alias
        history.Record(new Keyless.Core.V2.HistoryEntry(Guid.NewGuid(), Guid.NewGuid(), now.AddMinutes(-30), "Codex", "Codex", null,
            "帮我切到千问。", "帮我切到千问。", "帮我切到DeepSeek。", TextChoice.Base, DeliveryDisposition.Confirmed), now);
        history.Record(new Keyless.Core.V2.HistoryEntry(Guid.NewGuid(), Guid.NewGuid(), now.AddMinutes(-20), "Codex", "Codex", null,
            "这次先用千问。", "这次先用千问。", "这次先用DeepSeek。", TextChoice.Base, DeliveryDisposition.Confirmed), now);

        miner.RefreshFromHistory(history, now, lexicon);

        var snap = lexicon.Snapshot();
        Assert.Contains(snap.Terms, t => t.Written == "云舟" && t.Status == EntryStatus.Active);
        Assert.DoesNotContain(snap.Relations, r => r.Heard == "千问" && r.Written == "DeepSeek");
    }

    [Fact]
    public async Task CursorPrefixL2PassesReadOnlyPrefixIntoLlmPayload()
    {
        var llm = new CapturingLlm((_, _) => "把超时阈值调成五秒。");
        string raw = "嗯把超时阈值调成五秒";
        var plan = SpokenDirectiveParser.Parse(raw);
        var outcome = await TextPipelineV2.RunAsync(
            new PolishRequest(raw, plan, raw, Scene.Editor, [], [], [], false, ToneScene.AiCodingPrompt,
                CursorPrefix: "public const int NormalPolishTimeoutMs = "),
            llm, aiPolishEnabled: true, remainingBudgetMs: 5000, CancellationToken.None);

        Assert.Equal(TextChoice.Polished, outcome.Choice);
        Assert.Contains("\"cursorBefore\"", llm.LastBody);
        Assert.Contains("NormalPolishTimeoutMs", llm.LastBody);
    }

    [Fact]
    public async Task NegationContrastAndAmbiguousHomophonesAreStrictlyProtected()
    {
        var lexicon = new UnifiedLexicon();

        // 1. Contrast / negation sentences MUST NEVER reverse meaning
        Assert.Equal("先备份，不是先删除。", LocalFallbackPolisher.Polish("先备份，不是先删除。"));
        Assert.Equal("我要用千问，不是用豆包。", LocalFallbackPolisher.Polish("我要用千问，不是用豆包。"));

        // 2. Adverbial / quantifier / quoted animal homophones MUST NOT be over-replaced
        string[] protectedSentences =
        [
            "模型千万要保密。",
            "豆包有千万用户。",
            "文档中的“飞鼠”是动物。",
            "千万别删，一千万。"
        ];
        foreach (string s in protectedSentences)
        {
            var hints = lexicon.MatchedHintsFor(s, "Codex", null);
            var plan = SpokenDirectiveParser.Parse(s, hasUnresolvedCandidateTerm: hints.Any(h => !h.LocalOnly));
            var res = await TextPipelineV2.RunAsync(
                new PolishRequest(s, plan, s, Scene.Editor, [], hints, [], false, ToneScene.AiCodingPrompt),
                llm: null, aiPolishEnabled: true, remainingBudgetMs: 5000, CancellationToken.None);
            Assert.Equal(s, res.FinalText);
        }

        // 3. Explicit oral self-correction & clear AI-context mishearing still work
        Assert.Equal("先备份。", LocalFallbackPolisher.Polish("先删掉，不对，先备份。"));
        var aiHints = lexicon.MatchedHintsFor("豆包和千万哪个好。", "Codex", null);
        Assert.Equal("豆包和千问哪个好？", LocalFallbackPolisher.Polish("豆包和千万哪个好。", aiHints));
    }

    [Fact]
    public async Task ShortRepliesSkipCloudLlmAndNoPunctuationKeepVerbatimWorks()
    {
        int llmCalls = 0;
        var llm = new CapturingLlm((_, _) => { llmCalls++; return "should-not-run"; });

        foreach (string reply in new[] { "收到", "好的", "我在家", "我已经到了" })
        {
            var plan = SpokenDirectiveParser.Parse(reply);
            Assert.True(plan.SkipLlmFastPath, $"Expected fast-path skip for '{reply}'");
            var res = await TextPipelineV2.RunAsync(
                new PolishRequest(reply, plan, reply, Scene.Chat, [], [], [], false, ToneScene.InstantChat),
                llm, aiPolishEnabled: true, remainingBudgetMs: 5000, CancellationToken.None);
            Assert.Equal(TextChoice.Base, res.Choice);
            Assert.Contains("FAST_PATH_SKIP", res.Reasons);
        }
        Assert.Equal(0, llmCalls);

        // Zero-punctuation verbatim command ("保留原话嗯那个明天见。") strips cue and skips LLM
        var keepPlan = SpokenDirectiveParser.Parse("保留原话嗯那个明天见。");
        Assert.Equal(SpokenAction.KeepVerbatim, keepPlan.Action);
        Assert.Equal("嗯那个明天见。", keepPlan.ContentText);
        var keepRes = await TextPipelineV2.RunAsync(
            new PolishRequest("保留原话嗯那个明天见。", keepPlan, "保留原话嗯那个明天见。", Scene.Chat, [], [], [], false, ToneScene.InstantChat),
            llm, aiPolishEnabled: true, remainingBudgetMs: 5000, CancellationToken.None);
        Assert.Equal(TextChoice.Raw, keepRes.Choice);
        Assert.Equal("嗯那个明天见。", keepRes.FinalText);
        Assert.Equal(0, llmCalls);
    }

    [Fact]
    public async Task UnifiedLexiconHandlesMenuUndoCascadingPauseLocalOnlyPrivacyOneTimeMigrationAndTombstones()
    {
        var now = DateTimeOffset.UtcNow;
        var tmpDir = Directory.CreateTempSubdirectory();
        try
        {
            string lexPath = Path.Combine(tmpDir.FullName, "lexicon-v2.dat");
            var lex = new UnifiedLexicon(lexPath);

            // 1. Menu remember ("添加到个人词典") supports immediate Undo cleanly
            var menuReceipt = lex.RememberInScope("NeptuneMenu", null, TermScope.Global, "", alwaysReplace: false, now);
            Assert.NotNull(menuReceipt);
            Assert.True(menuReceipt!.CreatedTerm);
            Assert.Contains(lex.Snapshot().Terms, t => t.Written == "NeptuneMenu");
            Assert.True(lex.UndoRemember(menuReceipt));
            Assert.DoesNotContain(lex.Snapshot().Terms, t => t.Written == "NeptuneMenu");

            // 2. Cascading pause stops AlwaysReplace AND ambiguous "千万别删，一千万" is always guarded
            var qRel = lex.AddManualRelation("千万", "千问", alwaysReplace: true, TermScope.Global, "", localOnly: false, now);
            Assert.Equal("千万别删，一千万。", lex.ApplyAlwaysReplace("千万别删，一千万。", "Codex", null).Text);
            Assert.True(lex.ToggleTermStatus(qRel.TermId)); // Pause term -> cascades to relation
            Assert.Equal("请用千万模型。", lex.ApplyAlwaysReplace("请用千万模型。", "Codex", null).Text);

            // 3. DeleteByWordRule removes both term & replacement relation permanently
            lex.AddManualRelation("云洲", "云舟", alwaysReplace: true, TermScope.Global, "", localOnly: false, now);
            Assert.Equal("请打开云舟项目。", lex.ApplyAlwaysReplace("请打开云洲项目。", "Codex", null).Text);
            Assert.True(lex.DeleteByWordRule("云洲", "云舟"));
            Assert.Equal("请打开云洲项目。", lex.ApplyAlwaysReplace("请打开云洲项目。", "Codex", null).Text);

            // 4. Tombstone prevents slow-burn history miner from resurrecting deleted term
            var history = new HistoryStore();
            history.Record(new Keyless.Core.V2.HistoryEntry(Guid.NewGuid(), Guid.NewGuid(), now.AddHours(-2), "Codex", "Codex", null,
                "请打开云洲项目。", "请打开云洲项目。", "请打开云舟项目。", TextChoice.Base, DeliveryDisposition.Confirmed), now);
            history.Record(new Keyless.Core.V2.HistoryEntry(Guid.NewGuid(), Guid.NewGuid(), now.AddHours(-1), "Codex", "Codex", null,
                "看看云洲的接口。", "看看云洲的接口。", "看看云舟的接口。", TextChoice.Base, DeliveryDisposition.Confirmed), now);
            new StyleAndHistoryMiner().RefreshFromHistory(history, now, lex);
            Assert.DoesNotContain(lex.Snapshot().Terms, t => t.Written == "云舟");

            // 5. Cancel hotword (SetTermLocalOnly) + LocalOnly relation MUST NOT leak into cloud ASR or LLM payload
            lex.AddManual("ProjectNova", TermScope.Global, "", localOnly: false, nowUtc: now);
            Assert.Contains("ProjectNova", lex.SelectForCloud("Codex", null, 50, now).StandardTerms);
            Assert.True(lex.SetTermLocalOnly("ProjectNova", localOnly: true));
            Assert.DoesNotContain("ProjectNova", lex.SelectForCloud("Codex", null, 50, now).StandardTerms);

            lex.AddManualRelation("内部代号", "AlphaPrivate", alwaysReplace: false, TermScope.Global, "", localOnly: true, now);
            var privHints = lex.MatchedHintsFor("请记得更新内部代号。", "Codex", null);
            Assert.Contains(privHints, h => h.Written == "AlphaPrivate" && h.LocalOnly);
            var llm = new CapturingLlm((_, _) => "请记得更新内部代号。");
            var plan = SpokenDirectiveParser.Parse("请记得更新内部代号。", hasUnresolvedCandidateTerm: privHints.Any(h => !h.LocalOnly));
            await TextPipelineV2.RunAsync(
                new PolishRequest("请记得更新内部代号。", plan, "请记得更新内部代号。", Scene.Editor, [], privHints, [], false, ToneScene.AiCodingPrompt),
                llm, aiPolishEnabled: true, remainingBudgetMs: 5000, CancellationToken.None);
            Assert.DoesNotContain("AlphaPrivate", llm.LastBody);

            // 6. One-time legacy migration persists across restarts and NEVER overwrites user edits
            string migPath = Path.Combine(tmpDir.FullName, "mig-lexicon.dat");
            WordRule[] legacyWords = [new("旧词一", "LegacyOne"), new("旧词二", "LegacyTwo"), new("旧词三", "LegacyThree")];
            var firstBoot = new UnifiedLexicon(migPath);
            Assert.Equal(3, firstBoot.MigrateLegacyWordsOnce(legacyWords, [], now));
            Assert.Equal(3, firstBoot.EnableMigratedTermsForCloud());
            var t2 = firstBoot.Snapshot().Terms.First(t => t.Written == "LegacyTwo");
            var t3 = firstBoot.Snapshot().Terms.First(t => t.Written == "LegacyThree");
            firstBoot.ToggleTermStatus(t2.TermId); // Pause LegacyTwo
            firstBoot.DeleteTerm(t3.TermId);       // Delete LegacyThree

            // Simulate restart with same legacy settings.json
            var secondBoot = new UnifiedLexicon(migPath);
            Assert.Equal(0, secondBoot.MigrateLegacyWordsOnce(legacyWords, [], now));
            var snap2 = secondBoot.Snapshot();
            Assert.Equal(2, snap2.Terms.Length);
            Assert.False(snap2.Terms.First(t => t.Written == "LegacyOne").LocalOnly);
            Assert.Equal(EntryStatus.Paused, snap2.Terms.First(t => t.Written == "LegacyTwo").Status);
            Assert.DoesNotContain(snap2.Terms, t => t.Written == "LegacyThree");
        }
        finally { tmpDir.Delete(true); }
    }
}
