using System.Buffers.Binary;
using System.Net.WebSockets;
using System.Text.Json;

namespace Keyless.Core;

/// <summary>One duplex task per dictation. No disk staging and no cross-provider retry.</summary>
public sealed class QwenRealtime : ISpeechApi
{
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
        var key = OnlinePolish.CheckKey(apiKey);
        var endpoint = new Uri($"wss://{Workspace}.cn-beijing.maas.aliyuncs.com/api-ws/v1/inference");
        _connect = async token =>
        {
            var ws = new ClientWebSocket();
            try
            {
                ws.Options.SetRequestHeader("Authorization", "Bearer " + key);
                await ws.ConnectAsync(endpoint, token).ConfigureAwait(false);
                return ws;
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

    internal Dictionary<string, int> Hotwords(Preferences prefs, WritingStyle style)
    {
        if (style == WritingStyle.Verbatim || !prefs.TechnicalTerms) return [];
        var terms = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        if (ShareWords)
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
        foreach (var word in new[] { "Keyless", "Codex", "GitHub", "API", "Python" }) terms.TryAdd(word, 2);
        return terms;
    }

    public async Task<string> TranscribeAsync(IAsyncEnumerable<float[]> frames, Preferences prefs,
        WritingStyle style, Action<string> preview, CancellationToken token)
    {
        using var session = CancellationTokenSource.CreateLinkedTokenSource(token);
        session.CancelAfter(TimeSpan.FromSeconds(6));
        try
        {
            using var socket = await _connect(session.Token).ConfigureAwait(false);
            var id = Guid.NewGuid().ToString("N");
            var parameters = new Dictionary<string, object>
            {
                ["format"] = "pcm", ["sample_rate"] = 16000, ["intermediate_result_enabled"] = true,
                // The unmodified transcript must be available for review.
                ["disfluency_removal_enabled"] = false
            };
            if (prefs.Language == SpeechLanguage.Mandarin) parameters["language_hints"] = new[] { "zh", "en" };
            var words = Hotwords(prefs, style);
            if (words.Count > 0) parameters["vocabulary"] = words;
            await SendAsync(socket, id, "run-task", new
            {
                task_group = "audio", task = "asr", function = "recognition", input = new { },
                model = "qwen-audio-3.1-asr-flash-message", parameters
            }, session.Token).ConfigureAwait(false);

            var buffer = new byte[64 * 1024];
            using (var started = await ReadAsync(socket, buffer, session.Token).ConfigureAwait(false))
                if (Event(started, id) != "task-started") throw new InvalidDataException();
            session.CancelAfter(Timeout.InfiniteTimeSpan);
            bool finishing = false;
            var results = ReceiveAsync(socket, buffer, id, preview, () => Volatile.Read(ref finishing), session.Token);
            try
            {
                var pcm = new byte[2048];
                await foreach (var frame in frames.WithCancellation(session.Token).ConfigureAwait(false))
                {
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
        catch (Exception ex) when (ex is WebSocketException or HttpRequestException or InvalidDataException
            or JsonException or InvalidOperationException or KeyNotFoundException or OperationCanceledException)
        {
            token.ThrowIfCancellationRequested();
            throw new OnlineSpeechException();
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
        return header.GetProperty("event").GetString();
    }

    private static async Task<string> ReceiveAsync(WebSocket socket, byte[] buffer, string id,
        Action<string> preview, Func<bool> finishing, CancellationToken token)
    {
        var sentences = new SortedDictionary<int, (string Text, bool Final)>();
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
                    sentences[n] = (text, sentence.GetProperty("sentence_end").GetBoolean());
                    if (text.Length > 0) preview(text);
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

public sealed class OnlineSpeechException() : InvalidOperationException("千问识别未完成，请检查网络、北京地域的业务空间和 API 密钥。");
