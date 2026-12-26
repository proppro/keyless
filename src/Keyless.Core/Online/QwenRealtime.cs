using System.Buffers.Binary;
using System.Net;
using System.Net.WebSockets;
using System.Text.Json;

namespace Keyless.Core;

public interface ISpeechApi
{
    Task<string> TranscribeAsync(IAsyncEnumerable<float[]> frames, Preferences prefs, WritingStyle style,
        Action<string> preview, CancellationToken token);
}

/// <summary>One duplex task per dictation. No disk staging and no cross-provider retry.</summary>
public sealed class QwenRealtime : ISpeechApi
{
    public const string Model = "qwen-audio-3.1-asr-flash-streaming";
    private readonly Func<CancellationToken, Task<WebSocket>> _connect;
    public string Workspace { get; }
    public bool ShareWords { get; }

    public QwenRealtime(string workspace, string apiKey, bool shareWords)
    {
        Workspace = workspace.Trim();
        if (Workspace.Length is 0 or > 63 || Workspace[0] == '-' || Workspace[^1] == '-' ||
            Workspace.Any(c => !char.IsAsciiLetterOrDigit(c) && c != '-'))
            throw new ArgumentException("请填写北京地域的业务空间 ID，不要粘贴网址。");
        ShareWords = shareWords;
        var key = apiKey.Trim();
        if (key.Length is 0 or > 2048 || key.Any(c => c is < '!' or > '~'))
            throw new ArgumentException("请输入有效的千问 API Key。");
        var endpoint = new Uri($"wss://{Workspace}.cn-beijing.maas.aliyuncs.com/api-ws/v1/inference");
        _connect = async token =>
        {
            var ws = new ClientWebSocket();
            try
            {
                ws.Options.CollectHttpResponseDetails = true;
                ws.Options.SetRequestHeader("Authorization", "Bearer " + key);
                await ws.ConnectAsync(endpoint, token).ConfigureAwait(false);
                return ws;
            }
            catch (WebSocketException) when (ws.HttpStatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden
                or HttpStatusCode.TooManyRequests)
            {
                var status = ws.HttpStatusCode;
                ws.Dispose();
                throw new OnlineSpeechException(status == HttpStatusCode.TooManyRequests
                    ? "请求受限，请检查百炼额度或稍后再试。" : "请检查 API Key 和北京地域的业务空间权限。");
            }
            catch { ws.Dispose(); throw; }
        };
    }

    internal QwenRealtime(WebSocket transport, bool shareWords)
    {
        Workspace = "test";
        ShareWords = shareWords;
        _connect = _ => Task.FromResult(transport);
    }

    public static bool ValidName(string? name) =>
        name is { Length: >= 2 and <= 24 } && name.Any(char.IsLetter) &&
        name.All(c => char.IsAsciiLetterOrDigit(c) || c is >= '一' and <= '鿿' or '+' or '#');

    internal Dictionary<string, int> Hotwords(Preferences prefs, WritingStyle style) =>
        SharedHotwords(prefs, style, ShareWords);

    internal static Dictionary<string, int> SharedHotwords(Preferences prefs, WritingStyle style, bool shareWords = false)
    {
        if (style == WritingStyle.Verbatim || !prefs.TechnicalTerms) return [];
        var terms = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        // Only names explicitly approved in the teaching dialogue, never a correction source.
        foreach (var name in prefs.SharedNames.Reverse())
        {
            if (ValidName(name)) terms.TryAdd(name, 4);
            if (terms.Count >= Writing.MaxRules) break;
        }
        if (prefs.SessionWeights != null)
        {
            foreach (var (name, weight) in prefs.SessionWeights)
            {
                if (terms.Count >= Writing.MaxRules) break;
                if (ValidName(name)) terms.TryAdd(name, Math.Clamp(weight, 2, 4));
            }
        }
        if (shareWords)
        {
            foreach (var rule in prefs.Words.Reverse())
            {
                var word = rule.Written.Trim();
                if (word.Length is < 2 or > 24 ||
                    !word.All(c => char.IsAsciiLetterOrDigit(c) || c is >= '一' and <= '鿿' or '+' or '#' or '-')) continue;
                terms.TryAdd(word, 3);
                if (terms.Count == 12) break;
            }
        }
        terms.TryAdd("Antigravity", 3);
        terms.TryAdd("Gemini", 3);
        foreach (var word in new[] { "Keyless", "Codex", "GitHub", "API", "Python", "ChatGPT", "DeepSeek", "千问", "豆包" }) terms.TryAdd(word, 2);
        return terms;
    }

    // Validate the same ASR task as a real dictation without opening an audio device.
    // A successful upgrade alone does not prove the account has permission to use the model.
    public Task VerifyAsync(CancellationToken token) =>
        RunAsync(null, new Preferences(), WritingStyle.Natural, _ => { }, token);

    public Task<string> TranscribeAsync(IAsyncEnumerable<float[]> frames, Preferences prefs,
        WritingStyle style, Action<string> preview, CancellationToken token) =>
        RunAsync(frames, prefs, style, preview, token);

    private async Task<string> RunAsync(IAsyncEnumerable<float[]>? frames, Preferences prefs,
        WritingStyle style, Action<string> preview, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using var session = CancellationTokenSource.CreateLinkedTokenSource(token);
        session.CancelAfter(TimeSpan.FromSeconds(6));
        try
        {
            using var socket = await _connect(session.Token).ConfigureAwait(false);
            var id = Guid.NewGuid().ToString("N");
            var parameters = new Dictionary<string, object>
            {
                ["format"] = "pcm", ["sample_rate"] = 16000,
                ["vad_model"] = "near_meeting_16k", ["heartbeat"] = true
            };
            if (prefs.Language == SpeechLanguage.Mandarin) parameters["language_hints"] = new[] { "zh", "en" };
            var words = Hotwords(prefs, style);
            if (words.Count > 0) parameters["vocabulary"] = words;
            await SendAsync(socket, id, "run-task", new
            {
                task_group = "audio", task = "asr", function = "recognition", input = new { },
                model = Model, parameters
            }, session.Token).ConfigureAwait(false);

            var buffer = new byte[64 * 1024];
            using (var started = await ReadAsync(socket, buffer, session.Token).ConfigureAwait(false))
                if (Event(started, id) != "task-started") throw new InvalidDataException();
            if (frames == null)
            {
                // End the empty probe. Some servers report "no speech" after finish-task.
                // Only task-started proves access, never count an empty probe as a transcription.
                await SendAsync(socket, id, "finish-task", new { input = new { } }, session.Token).ConfigureAwait(false);
                await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "", session.Token).ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
                return "";
            }
            session.CancelAfter(Timeout.InfiniteTimeSpan);
            bool finishing = false;
            var results = ReceiveAsync(socket, buffer, id, preview, () => Volatile.Read(ref finishing), session.Token);
            try
            {
                var pcm = new byte[2048];
                await foreach (var frame in frames.WithCancellation(session.Token).ConfigureAwait(false))
                {
                    session.Token.ThrowIfCancellationRequested();
                    if (results.IsCompleted) { await results.ConfigureAwait(false); throw new InvalidDataException(); }
                    if (frame.Length == 0) continue;
                    if (pcm.Length < frame.Length * 2) pcm = new byte[frame.Length * 2];
                    for (int i = 0; i < frame.Length; i++)
                        BinaryPrimitives.WriteInt16LittleEndian(pcm.AsSpan(i * 2),
                            (short)Math.Clamp((int)(frame[i] * 32768), short.MinValue, short.MaxValue));
                    session.CancelAfter(TimeSpan.FromSeconds(5));
                    await socket.SendAsync(pcm.AsMemory(0, frame.Length * 2), WebSocketMessageType.Binary,
                        true, session.Token).ConfigureAwait(false);
                    session.CancelAfter(Timeout.InfiniteTimeSpan);
                }
                session.CancelAfter(TimeSpan.FromSeconds(6));
                Volatile.Write(ref finishing, true);
                await SendAsync(socket, id, "finish-task", new { input = new { } }, session.Token).ConfigureAwait(false);
                return await results.ConfigureAwait(false);
            }
            finally
            {
                session.Cancel();
                // Observe the receiver even when capture or sending failed first.
                if (!results.IsCompletedSuccessfully)
                    await ((Task)results).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            }
        }
        catch (OnlineSpeechException)
        {
            token.ThrowIfCancellationRequested();
            throw;
        }
        catch (Exception ex) when (ex is WebSocketException or HttpRequestException or InvalidDataException
            or JsonException or InvalidOperationException or KeyNotFoundException or OperationCanceledException)
        {
            token.ThrowIfCancellationRequested();
            throw ex is OperationCanceledException
                ? new OnlineSpeechException("千问响应超时，请稍后重试。")
                : new OnlineSpeechException();
        }
    }

    private static ValueTask SendAsync(WebSocket socket, string id, string action, object payload, CancellationToken token) =>
        socket.SendAsync(JsonSerializer.SerializeToUtf8Bytes(new
        {
            header = new { action, task_id = id, streaming = "duplex" }, payload
        }).AsMemory(), WebSocketMessageType.Text, true, token);

    private static async Task<JsonDocument> ReadAsync(WebSocket socket, byte[] buffer, CancellationToken token)
    {
        int count = 0;
        while (count < buffer.Length)
        {
            var part = await socket.ReceiveAsync(buffer.AsMemory(count), token).ConfigureAwait(false);
            if (part.MessageType != WebSocketMessageType.Text) throw new InvalidDataException();
            count += part.Count;
            if (part.EndOfMessage) return JsonDocument.Parse(buffer.AsMemory(0, count));
        }
        throw new InvalidDataException();
    }

    private static string? Event(JsonDocument message, string id)
    {
        var header = message.RootElement.GetProperty("header");
        if (header.GetProperty("task_id").GetString() != id) throw new InvalidDataException();
        var kind = header.GetProperty("event").GetString();
        if (kind == "task-failed")
        {
            // Never expose raw server responses (which may quote user input or a key).
            var code = header.TryGetProperty("error_code", out var value) ? value.GetString() : null;
            throw new OnlineSpeechException(code switch
            {
                "InvalidApiKey" or "AccessDenied" or "Forbidden" or "Unauthorized" or "Model.AccessDenied"
                    => "请检查千问密钥和模型权限。",
                "Throttling" or "QuotaExceeded" or "Arrearage" or "FreeTierOnly"
                    => "请求受限，请检查百炼额度或稍后再试。",
                "InvalidParameter" or "ModelNotFound" => "请确认北京地域已开通千问 3.1 Flash 流式语音识别。",
                _ => "千问未完成转写，请检查模型权限和额度。"
            });
        }
        return kind;
    }

    private static async Task<string> ReceiveAsync(WebSocket socket, byte[] buffer, string id,
        Action<string> preview, Func<bool> finishing, CancellationToken token)
    {
        var sentences = new SortedDictionary<int, (string Text, bool Final)>();
        int length = 0;
        while (true)
        {
            using var message = await ReadAsync(socket, buffer, token).ConfigureAwait(false);
            switch (Event(message, id))
            {
                case "result-generated":
                    var sentence = message.RootElement.GetProperty("payload").GetProperty("output").GetProperty("sentence");
                    if (sentence.TryGetProperty("heartbeat", out var beat) && beat.ValueKind == JsonValueKind.True) continue;
                    if (!sentence.GetProperty("sentence_id").TryGetInt32(out int n) || n <= 0 || n > 4096)
                        throw new InvalidDataException();
                    var text = sentence.GetProperty("text").GetString() ?? "";
                    if (sentences.TryGetValue(n, out var previous) && previous.Final) continue;
                    length += text.Length - (previous.Text?.Length ?? 0);
                    if (length > 32000 || text.Any(c => char.IsControl(c) && c is not ('\r' or '\n' or '\t')))
                        throw new InvalidDataException();
                    sentences[n] = (text, sentence.GetProperty("sentence_end").GetBoolean());
                    // Each update revises one sentence. Only expose a contiguous transcript.
                    if (sentences.Keys.Last() == sentences.Count)
                        preview(string.Concat(sentences.Values.Select(s => s.Text)));
                    break;
                case "task-finished":
                    if (!finishing() || sentences.Any(p => !p.Value.Final || p.Key > sentences.Count))
                        throw new InvalidDataException();
                    return string.Concat(sentences.Values.Select(s => s.Text)).Trim();
                default:
                    throw new InvalidDataException();
            }
        }
    }
}

public sealed class OnlineSpeechException(string message = "无法连接千问，请检查网络和北京地域业务空间 ID。")
    : InvalidOperationException(message);
