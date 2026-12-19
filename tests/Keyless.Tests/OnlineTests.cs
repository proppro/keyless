using System.Net;
using System.Net.WebSockets;
using System.Text.Json;
using System.Threading.Channels;
using Keyless.Core;

namespace Keyless.Tests;

public class OnlineTests
{
    private sealed class Handler(string reply, HttpStatusCode status = HttpStatusCode.OK) : HttpMessageHandler
    {
        public List<(Uri Uri, string? Auth, string Body)> Calls { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Calls.Add((request.RequestUri!, request.Headers.Authorization?.ToString(),
                await request.Content!.ReadAsStringAsync(token)));
            return new HttpResponseMessage(status) { Content = new StringContent(reply) };
        }
    }

    private static string Reply(string text, string finish = "stop") =>
        JsonSerializer.Serialize(new { choices = new[] { new { message = new { content = text }, finish_reason = finish } } });

    [Theory]
    [InlineData(TextProvider.DeepSeek, "https://api.deepseek.com/chat/completions", "deepseek-flash")]
    [InlineData(TextProvider.OpenAI, "https://api.openai.com/v1/chat/completions", "gpt-6-luna")]
    public async Task SendsOnlyTheSelectedDraftAndRequiresReview(TextProvider provider, string endpoint, string model)
    {
        var handler = new Handler(Reply("请明天检查 GitHub。"));
        using var client = new HttpClient(handler);
        var service = new OnlinePolish(provider, "demo-key", client);
        var before = new DictationPlan("嗯，请明天检查 GitHub。", ReviewReason.None);
        var (plan, note) = await service.PreviewAsync(before, WritingStyle.Natural, default);
        Assert.Null(note);
        Assert.Equal(new DictationPlan("请明天检查 GitHub。", ReviewReason.Online), plan);
        var (uri, auth, body) = Assert.Single(handler.Calls);
        Assert.Equal(endpoint, uri.ToString());
        Assert.Equal("Bearer demo-key", auth);
        Assert.DoesNotContain("demo-key", body);
        var payload = JsonDocument.Parse(body).RootElement;
        Assert.Equal(model, payload.GetProperty("model").GetString());
        var messages = payload.GetProperty("messages");
        Assert.Equal(2, messages.GetArrayLength());
        Assert.Equal(before.Text, messages[1].GetProperty("content").GetString());
        if (provider == TextProvider.OpenAI)
        {
            Assert.False(payload.GetProperty("store").GetBoolean());
            Assert.Equal("none", payload.GetProperty("reasoning_effort").GetString());
        }
        else Assert.Equal("disabled", payload.GetProperty("thinking").GetProperty("type").GetString());
    }

    [Fact]
    public async Task DoNotSendVerbatimSensitivePlansOrEmptyDrafts()
    {
        var handler = new Handler("");
        using var client = new HttpClient(handler);
        var editor = new OnlinePolish(TextProvider.OpenAI, "demo", client);
        foreach (var (style, review, text) in new[]
        {
            (WritingStyle.Verbatim, ReviewReason.None, "raw"),
            (WritingStyle.Chat, ReviewReason.Correction, "明天"),
            (WritingStyle.Natural, ReviewReason.List, "1. 甲\n2. 乙"),
            (WritingStyle.Natural, ReviewReason.None, "   "),
            (WritingStyle.Natural, ReviewReason.None, new string('大', 8001))
        })
        {
            var local = new DictationPlan(text, review);
            Assert.Same(local, (await editor.PreviewAsync(local, style, default)).Plan);
        }
        Assert.Empty(handler.Calls);
    }

    [Fact]
    public async Task InvalidPartialOrChangedFactsReturnLocalDraft()
    {
        var local = new DictationPlan("不要转账 300 元。", ReviewReason.None);
        foreach (var reply in new[] { "bad", "{}", "{\"choices\":[]}", Reply("不要转账 300 元。", "length"),
            Reply("不要转账 3000 元。"), Reply("转账 300 元。"), Reply(""), Reply("不要转账 300 元。\0") })
        {
            using var client = new HttpClient(new Handler(reply));
            var (plan, notice) = await new OnlinePolish(TextProvider.DeepSeek, "demo", client)
                .PreviewAsync(local, WritingStyle.Chat, default);
            Assert.Same(local, plan);
            Assert.NotNull(notice);
        }
    }

    [Fact]
    public async Task RetryIsNeverSentToAnotherProviderAndCancellationPropagates()
    {
        var local = new DictationPlan("你好", ReviewReason.None);
        var handler = new Handler("not displayed", HttpStatusCode.TooManyRequests);
        using var client = new HttpClient(handler);
        var editor = new OnlinePolish(TextProvider.DeepSeek, "demo", client);
        Assert.Same(local, (await editor.PreviewAsync(local, WritingStyle.Chat, default)).Plan);
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            editor.PreviewAsync(local, WritingStyle.Chat, cancelled.Token));
        Assert.Single(handler.Calls);
    }

    [Theory]
    [InlineData("a.com")]
    [InlineData("user@host")]
    [InlineData("x/y")]
    [InlineData("")]
    [InlineData("-workspace")]
    public void WorkspaceMustBeOneHostLabel(string workspace) =>
        Assert.Throws<ArgumentException>(() => new QwenRealtime(workspace, "example", false));

    [Fact]
    public void DictionaryUploadIsIndependentOptInAndExcludesMisrecognitions()
    {
        var settings = new Preferences { Words = [new("误听", "FlyCloud"), new("另一个", "C#"), new("网址", "https://a.b")] };
        var normal = new QwenRealtime("ws-123", "demo", false);
        var shared = new QwenRealtime("ws-123", "demo", true);
        Assert.DoesNotContain("FlyCloud", normal.Hotwords(settings, settings.Style).Keys);
        var terms = shared.Hotwords(settings, settings.Style);
        Assert.Contains("FlyCloud", terms.Keys);
        Assert.Contains("C#", terms.Keys);
        Assert.DoesNotContain("误听", terms.Keys);
        Assert.DoesNotContain("https://a.b", terms.Keys);
        Assert.Empty(shared.Hotwords(settings, WritingStyle.Verbatim));
        Assert.Empty(shared.Hotwords(settings with { TechnicalTerms = false }, settings.Style));
    }

    [Fact]
    public async Task ReplaysOnlyConsumedPrefixThenDrainsNewFramesWithoutLoss()
    {
        var queue = new PcmQueue();
        foreach (short value in new short[] { 100, 200, 300 }) queue.Push(BitConverter.GetBytes(value));
        queue.Complete();
        await using var capture = new ReplayCapture(queue.Read(), default);
        int sent = 0;
        await foreach (var frame in capture.Live())
            if (++sent == 2) break;
        List<int> replay = [];
        await foreach (var frame in capture.Replay()) replay.Add((int)(frame[0] * 32768));
        Assert.Equal([100, 200, 300], replay);
    }

    [Fact]
    public async Task CaptureErrorsCannotBeReplayedAsCompleteAudio()
    {
        var queue = new PcmQueue();
        queue.Complete(new InvalidOperationException("录音中断"));
        await using var capture = new ReplayCapture(queue.Read(), default);
        await Assert.ThrowsAsync<InvalidOperationException>(async () =>
        {
            await foreach (var frame in capture.Live()) Assert.Fail("Unexpected frame");
        });
        Assert.False(capture.CanRetry);
    }

    private static PcmQueue Input()
    {
        var queue = new PcmQueue();
        queue.Push([0, 128, 255, 127, 0, 0]);
        queue.Complete();
        return queue;
    }

    [Fact]
    public async Task SpeechUsesMonoPcmAndReplacesInterimsBySentenceId()
    {
        var socket = new ScriptedSocket();
        var service = new QwenRealtime(socket, false);
        var partials = new List<string>();
        var text = await service.TranscribeAsync(Input().Read(), new(), WritingStyle.Natural, partials.Add, default);
        Assert.Equal("欢迎使用 Keyless。", text);
        Assert.Contains("欢迎试", partials);
        Assert.Equal(new byte[] { 0, 128, 255, 127, 0, 0 }, Assert.Single(socket.Audio));
        Assert.Equal(new[] { "run-task", "finish-task" }, socket.Commands);
        var args = socket.Start.GetProperty("payload").GetProperty("parameters");
        Assert.Equal(16000, args.GetProperty("sample_rate").GetInt32());
        Assert.True(args.GetProperty("intermediate_result_enabled").GetBoolean());
        Assert.False(args.GetProperty("disfluency_removal_enabled").GetBoolean());
    }

    [Theory]
    [InlineData("failed")]
    [InlineData("partial")]
    [InlineData("wrong-task")]
    [InlineData("missing")]
    public async Task NeverDeliverIncompleteOrMismatchedSessions(string problem)
    {
        var socket = new ScriptedSocket(problem);
        await Assert.ThrowsAsync<OnlineSpeechException>(() => new QwenRealtime(socket, false)
            .TranscribeAsync(Input().Read(), new(), WritingStyle.Verbatim, _ => { }, default));
        Assert.False(socket.Start.GetProperty("payload").GetProperty("parameters").TryGetProperty("vocabulary", out _));
    }

    [Fact]
    public async Task CancellingPendingTranscriptionStopsTheReceiver()
    {
        var socket = new ScriptedSocket("wait");
        using var cancel = new CancellationTokenSource();
        var task = new QwenRealtime(socket, false)
            .TranscribeAsync(Input().Read(), new(), WritingStyle.Chat, _ => { }, cancel.Token);
        await socket.Commit.Task.WaitAsync(TimeSpan.FromSeconds(2));
        cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => task.WaitAsync(TimeSpan.FromSeconds(2)));
    }

    [Fact]
    public async Task ConnectionChecksTheModelWithoutSendingAudio()
    {
        var socket = new ScriptedSocket();
        await new QwenRealtime(socket, false, cleanSpeech: true).VerifyAsync(default);
        Assert.Empty(socket.Audio);
        Assert.Equal(new[] { "run-task", "finish-task" }, socket.Commands);
        Assert.Equal("qwen-audio-3.1-asr-flash-message", socket.Start.GetProperty("payload").GetProperty("model").GetString());
        Assert.True(socket.Start.GetProperty("payload").GetProperty("parameters").GetProperty("disfluency_removal_enabled").GetBoolean());
    }

    [Theory]
    [InlineData("AccessDenied", "权限")]
    [InlineData("QuotaExceeded", "额度")]
    [InlineData("ModelNotFound", "3.1")]
    [InlineData("new-error", "未完成")]
    public async Task ARejectedStartDoesNotSendAudioOrEchoServerDetails(string code, string hint)
    {
        var socket = new ScriptedSocket("reject", code);
        var service = new QwenRealtime(socket, false, cleanSpeech: true);
        var ex = await Assert.ThrowsAsync<OnlineSpeechException>(() =>
            service.TranscribeAsync(Input().Read(), new(), WritingStyle.Natural, _ => Assert.Fail(), default));
        Assert.DoesNotContain("sensitive", ex.Message);
        Assert.Contains(hint, ex.Message);
        Assert.Empty(socket.Audio);
        Assert.Equal("run-task", Assert.Single(socket.Commands));
    }

    [Fact]
    public async Task SendsOnlyApprovedSpellingsAndBuiltInsOnTheWire()
    {
        var socket = new ScriptedSocket();
        var service = new QwenRealtime(socket, shareWords: false, cleanSpeech: true);
        var prefs = new Preferences
        {
            Words = [new("云兔", "CloudHop"), new("机密", "PrivateProject")],
            SharedNames = ["CloudHop"]
        };
        prefs.Validate();
        await service.TranscribeAsync(Input().Read(), prefs, WritingStyle.Natural, _ => { }, default);
        var terms = socket.Start.GetProperty("payload").GetProperty("parameters").GetProperty("vocabulary");
        Assert.Equal(4, terms.GetProperty("CloudHop").GetInt32());
        Assert.Equal(3, terms.GetProperty("Gemini").GetInt32());
        Assert.Equal(3, terms.GetProperty("Antigravity").GetInt32());
        Assert.False(terms.TryGetProperty("云兔", out _));
        Assert.False(terms.TryGetProperty("PrivateProject", out _));
        Assert.False(terms.TryGetProperty("机密", out _));
        Assert.Empty(prefs.WithWords([new("云兔", "EditedName")]).SharedNames);
    }

    [Fact]
    public async Task MessageCleanupIsNativeToOneAsrCallAndDoesNotSendDictionary()
    {
        var socket = new ScriptedSocket("heartbeat");
        var service = new QwenRealtime(socket, shareWords: false, cleanSpeech: true);
        var transcript = await service.TranscribeAsync(Input().Read(),
            new Preferences { Words = [new("secret", "PrivateName")] }, WritingStyle.Natural, _ => { }, default);
        Assert.Equal("欢迎使用 Keyless。", transcript);
        Assert.Equal(new[] { "run-task", "finish-task" }, socket.Commands);
        Assert.DoesNotContain("PrivateName", socket.Start.ToString());
        var payload = socket.Start.GetProperty("payload");
        Assert.Equal("asr", payload.GetProperty("task").GetString());
        Assert.Equal("pcm", payload.GetProperty("parameters").GetProperty("format").GetString());
        Assert.True(payload.GetProperty("parameters").GetProperty("disfluency_removal_enabled").GetBoolean());
        Assert.Empty(payload.GetProperty("input").EnumerateObject());
    }

    [Fact]
    public async Task ProbeRequiresAnAcknowledgementForItsOwnSession()
    {
        var socket = new ScriptedSocket("bad-ack");
        await Assert.ThrowsAsync<OnlineSpeechException>(() => new QwenRealtime(socket, false).VerifyAsync(default));
        Assert.Empty(socket.Audio);
        Assert.Equal("run-task", Assert.Single(socket.Commands));
    }

    [Fact]
    public async Task CancelBeforeConnectSendsNoCommands()
    {
        var socket = new ScriptedSocket();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            new QwenRealtime(socket, false).VerifyAsync(new CancellationToken(true)));
        Assert.Empty(socket.Commands);
    }

    // Emulate a duplex server, including fragmented JSON and acknowledgements.
    private sealed class ScriptedSocket(string problem = "", string code = "") : WebSocket
    {
        private readonly Channel<(byte[] Data, bool End)> _events = Channel.CreateUnbounded<(byte[], bool)>();
        public TaskCompletionSource Commit { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public List<byte[]> Audio { get; } = [];
        public List<string> Commands { get; } = [];
        public JsonElement Start { get; private set; }
        public override WebSocketState State => WebSocketState.Open;
        public override string? CloseStatusDescription => null;
        public override WebSocketCloseStatus? CloseStatus => null;
        public override string? SubProtocol => null;
        public override void Dispose() => _events.Writer.TryComplete();
        public override void Abort() => Dispose();
        public override Task CloseAsync(WebSocketCloseStatus status, string? description, CancellationToken token) => Task.CompletedTask;
        public override Task CloseOutputAsync(WebSocketCloseStatus status, string? description, CancellationToken token) => Task.CompletedTask;

        public override async Task<WebSocketReceiveResult> ReceiveAsync(ArraySegment<byte> buffer, CancellationToken token)
        {
            var (data, end) = await _events.Reader.ReadAsync(token);
            data.CopyTo(buffer.AsSpan());
            return new WebSocketReceiveResult(data.Length, WebSocketMessageType.Text, end);
        }

        public override Task SendAsync(ArraySegment<byte> buffer, WebSocketMessageType type, bool end, CancellationToken token)
        {
            if (type == WebSocketMessageType.Binary)
            {
                Audio.Add(buffer.ToArray());
                return Task.CompletedTask;
            }
            var json = JsonDocument.Parse(buffer.AsMemory()).RootElement.Clone();
            var header = json.GetProperty("header");
            var id = header.GetProperty("task_id").GetString();
            var action = header.GetProperty("action").GetString()!;
            Commands.Add(action);

            void Emit(string name, int n = 0, string text = "", bool final = false)
            {
                var blob = JsonSerializer.SerializeToUtf8Bytes(new
                {
                    header = new { task_id = id, @event = name, error_code = code, error_message = "sensitive" },
                    payload = new { output = new { sentence = new { sentence_id = n, text, sentence_end = final, heartbeat = n == 0 } } }
                });
                _events.Writer.TryWrite((blob[..12], false));
                _events.Writer.TryWrite((blob[12..], true));
            }

            if (action == "run-task")
            {
                Start = json;
                if (problem == "reject") { Emit("task-failed"); return Task.CompletedTask; }
                if (problem == "bad-ack") id = "unrelated";
                Emit("task-started");
                if (problem == "heartbeat") Emit("result-generated");
                Emit("result-generated", 1, "欢迎试");
            }
            else
            {
                Assert.Equal(Start.GetProperty("header").GetProperty("task_id").GetString(), id);
                Commit.TrySetResult();
                if (problem == "wait") return Task.CompletedTask;
                if (problem == "wrong-task") id = "other";
                Emit("result-generated", 1, "欢迎使用 ", problem != "partial");
                Emit("result-generated", problem == "missing" ? 3 : 2, "Keyless。", true);
                Emit(problem == "failed" ? "task-failed" : "task-finished");
            }
            return Task.CompletedTask;
        }
    }
}
