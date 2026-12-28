using System.Buffers.Binary;
using System.IO.Compression;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Net.WebSockets;
using System.Text.Json;

namespace Keyless.Core;

// Speech and Ark use different credentials and endpoints. Never forward either key on redirects.
public sealed class DoubaoSpeech(string key, Action<long> billedMilliseconds) : ISpeechApi
{
    public const string Resource = "volc.seedasr.sauc.duration";

    private static readonly Uri Endpoint = new("wss://openspeech.bytedance.com/api/v3/sauc/bigmodel_async");

    // Request the same streaming model and configuration as dictation. Wait for
    // the server's first full response, without opening or sending microphone audio.
    public Task VerifyAsync(CancellationToken token) => RunAsync(null, new Preferences(), WritingStyle.Natural, _ => { }, token);

    public Task<string> TranscribeAsync(IAsyncEnumerable<float[]> frames, Preferences prefs,
        WritingStyle style, Action<string> preview, CancellationToken token) => RunAsync(frames, prefs, style, preview, token);

    internal static byte[] Configuration(Preferences prefs, WritingStyle style)
    {
        var request = new Dictionary<string, object>
        {
            ["model_name"] = "bigmodel",
            ["enable_punc"] = true,
            ["enable_itn"] = style != WritingStyle.Verbatim,
            ["enable_ddc"] = style != WritingStyle.Verbatim,
            ["result_type"] = "full",
            ["show_utterances"] = true
        };
        var words = QwenRealtime.SharedHotwords(prefs, style).Keys.Take(100).Select(word => new { word }).ToArray();
        if (words.Length > 0)
            request["corpus"] = new { context = JsonSerializer.Serialize(new { hotwords = words }) };
        return JsonSerializer.SerializeToUtf8Bytes(new {
            user = new { uid = "keyless" },
            audio = new { format = "pcm", codec = "raw", rate = 16000, bits = 16, channel = 1 },
            request
        });
    }

    private async Task<string> RunAsync(IAsyncEnumerable<float[]>? frames, Preferences prefs, WritingStyle style,
        Action<string> preview, CancellationToken token)
    {
        using var socket = new ClientWebSocket();
        using var transport = new HttpMessageInvoker(new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false });
        socket.Options.CollectHttpResponseDetails = true;
        socket.Options.SetRequestHeader("X-Api-Key", key);
        socket.Options.SetRequestHeader("X-Api-Resource-Id", Resource);
        socket.Options.SetRequestHeader("X-Api-Sequence", "-1");
        socket.Options.SetRequestHeader("X-Api-Connect-Id", Guid.NewGuid().ToString());
        socket.Options.SetRequestHeader("X-Api-Request-Id", Guid.NewGuid().ToString());
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(token);
        try
        {
            stop.CancelAfter(TimeSpan.FromSeconds(9));
            await socket.ConnectAsync(Endpoint, transport, stop.Token);
            var config = Configuration(prefs, style);
            await socket.SendAsync(Packet(0x10, config).AsMemory(), WebSocketMessageType.Binary, true, stop.Token);
            if (frames == null)
            {
                await ReceiveAsync(socket, preview, stop.Token, verifyOnly: true);
                await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "", stop.Token);
                return "";
            }
            stop.CancelAfter(Timeout.Infinite);
            var sending = SendAsync(socket, frames, stop.Token);
            var reading = ReceiveAsync(socket, preview, stop.Token);
            try
            {
                var first = await Task.WhenAny(sending, reading);
                await first;
                if (first == reading && !sending.IsCompleted)
                {
                    // A fast final reply can race the completion of the last WebSocket write.
                    try { await sending.WaitAsync(TimeSpan.FromMilliseconds(250), token); }
                    catch (TimeoutException) { throw new OnlineSpeechException("豆包提前结束了识别，请重试"); }
                }
                long samples = await sending;
                var (text, duration) = await reading;
                billedMilliseconds(duration > 0 ? duration : samples * 1000 / DictationTiming.SampleRate);
                return text;
            }
            finally
            {
                stop.Cancel();
                try { await Task.WhenAll(sending, reading); } catch { /* original exception takes precedence */ }
            }
        }
        catch (OnlineSpeechException) { throw; }
        catch (WebSocketException) when (socket.HttpStatusCode == System.Net.HttpStatusCode.Unauthorized)
        {
            throw new OnlineSpeechException("语音密钥无效。请在豆包语音控制台的「API 管理」中获取语音专用密钥。");
        }
        catch (WebSocketException) when (socket.HttpStatusCode == System.Net.HttpStatusCode.Forbidden)
        {
            throw new OnlineSpeechException("请在密钥所属项目开通豆包流式语音识别 2.0 小时版。");
        }
        catch (Exception) when (!token.IsCancellationRequested)
        {
            throw new OnlineSpeechException("豆包语音连接失败，请检查语音 API Key、2.0 小时版服务和网络。");
        }
    }

    internal static byte[] Packet(byte type, ReadOnlySpan<byte> body)
    {
        var packet = new byte[8 + body.Length];
        packet[0] = 0x11;
        packet[1] = type;
        packet[2] = type == 0x10 ? (byte)0x10 : (byte)0;
        BinaryPrimitives.WriteInt32BigEndian(packet.AsSpan(4), body.Length);
        body.CopyTo(packet.AsSpan(8));
        return packet;
    }

    internal static async Task<long> SendAsync(WebSocket socket, IAsyncEnumerable<float[]> frames, CancellationToken ct)
    {
        var chunk = new byte[3200]; // 100 ms. Keep the last full packet until the final flag is known.
        int offset = 0;
        long count = 0;
        await foreach (var frame in frames.WithCancellation(ct))
        {
            foreach (float sample in frame)
            {
                if (offset == chunk.Length)
                {
                    await socket.SendAsync(Packet(0x20, chunk).AsMemory(), WebSocketMessageType.Binary, true, ct);
                    offset = 0;
                }
                BinaryPrimitives.WriteInt16LittleEndian(chunk.AsSpan(offset), (short)Math.Clamp(sample * 32768, -32768, 32767));
                offset += 2;
                count++;
            }
        }
        await socket.SendAsync(Packet(0x22, chunk.AsSpan(0, offset)).AsMemory(), WebSocketMessageType.Binary, true, ct);
        return count;
    }

    private static async Task<(string, long)> ReceiveAsync(WebSocket socket, Action<string> preview, CancellationToken ct, bool verifyOnly = false)
    {
        var buffer = new byte[16384];
        using var message = new MemoryStream();
        string text = "";
        long duration = 0;
        while (true)
        {
            var part = await socket.ReceiveAsync(buffer.AsMemory(), ct);
            if (part.MessageType != WebSocketMessageType.Binary || message.Length + part.Count > 2_000_000)
                throw new InvalidDataException();
            message.Write(buffer, 0, part.Count);
            if (!part.EndOfMessage) continue;
            var reply = Decode(message.ToArray());
            message.SetLength(0);
            if (reply.Duration > 0) duration = reply.Duration;
            if (reply.Text.Length > 0 && reply.Text != text) preview(text = reply.Text);
            if (verifyOnly || reply.Final) return (text, duration);
        }
    }

    internal static (string Text, bool Final, long Duration) Decode(byte[] data)
    {
        if (data.Length < 8 || data[0] >> 4 != 1) throw new InvalidDataException();
        int type = data[1] >> 4, flags = data[1] & 15;
        if (type == 15) throw new OnlineSpeechException("豆包语音请求被拒绝，请检查语音密钥、服务授权或可用额度。");
        int pos = (data[0] & 15) * 4 + ((flags & 1) != 0 ? 4 : 0);
        if (type != 9 || pos < 4 || pos + 4 > data.Length ||
            BinaryPrimitives.ReadInt32BigEndian(data.AsSpan(pos)) != data.Length - pos - 4) throw new InvalidDataException();
        using var stream = new MemoryStream(data, pos + 4, data.Length - pos - 4);
        using var unzip = (data[2] & 15) == 1 ? new GZipStream(stream, CompressionMode.Decompress) : null;
        using var json = JsonDocument.Parse((Stream?)unzip ?? stream);
        var root = json.RootElement;
        if (root.TryGetProperty("code", out var code) && code.GetInt32() is not (0 or 20000000))
            throw new OnlineSpeechException("豆包未能识别音频，请检查语音服务。");
        string text = root.TryGetProperty("result", out var r) && r.ValueKind == JsonValueKind.Object &&
            r.TryGetProperty("text", out var t) ? t.GetString() ?? "" : "";
        long ms = root.TryGetProperty("audio_info", out var info) && info.TryGetProperty("duration", out var d) ? d.GetInt64() : 0;
        return (text, (flags & 2) != 0, ms);
    }
}

public sealed class DoubaoEditor(string apiKey, string model, Action<long, long> usage)
    : CompletionEditor(apiKey, model, usage, false)
{
    public const string DefaultModel = "doubao-seed-2-0-lite-260215";
}

public sealed class DeepSeekEditor(string apiKey, Action<long, long> usage)
    : CompletionEditor(apiKey, DefaultModel, usage, true)
{
    public const string DefaultModel = "deepseek-flash";

    public static async Task VerifyAsync(string key, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "https://api.deepseek.com/models");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
        using var response = await Client.SendAsync(request, ct);
        if (!response.IsSuccessStatusCode) throw new PlanException($"DeepSeek 验证失败（{(int)response.StatusCode}）");
        var models = await response.Content.ReadFromJsonAsync<JsonElement>(ct);
        if (!models.GetProperty("data").EnumerateArray().Any(m => m.GetProperty("id").GetString() == DefaultModel))
            throw new PlanException("此账号尚未开通 " + DefaultModel);
    }
}

public abstract class CompletionEditor : IPlanText
{
    private readonly string _key, _model;
    private readonly bool _deepSeek;
    private readonly Action<long, long> _usage;
    private protected CompletionEditor(string apiKey, string model, Action<long, long> usage, bool deepSeek)
        => (_key, _model, _usage, _deepSeek) = (apiKey, model, usage, deepSeek);

    protected static readonly HttpClient Client = new(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false });
    public async Task<string> AskAsync(string instructions, string content, CancellationToken ct)
    {
        string name = _deepSeek ? "DeepSeek" : "豆包";
        using var request = new HttpRequestMessage(HttpMethod.Post, _deepSeek
            ? "https://api.deepseek.com/chat/completions" : "https://ark.cn-beijing.volces.com/api/v3/chat/completions");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _key);
        var messages = new[] { new { role = "system", content = instructions }, new { role = "user", content } };
        int maxTokens = Math.Clamp(content.Length + 256, 256, 2048);
        request.Content = _deepSeek
            ? JsonContent.Create(new { model = _model, thinking = new { type = "disabled" }, temperature = 0.1, max_tokens = maxTokens, messages })
            : JsonContent.Create(new { model = _model, reasoning_effort = "minimal", temperature = 0.1, max_tokens = maxTokens, messages });
        using var response = await Client.SendAsync(request, ct);
        if (!response.IsSuccessStatusCode) throw new PlanException($"{name} 整理失败（{(int)response.StatusCode}），请检查密钥与模型授权。");
        var data = await response.Content.ReadFromJsonAsync<JsonElement>(ct);
        if (data.TryGetProperty("usage", out var u))
            _usage(u.GetProperty("prompt_tokens").GetInt64(), u.GetProperty("completion_tokens").GetInt64());
        var choice = data.GetProperty("choices")[0];
        if (choice.GetProperty("finish_reason").GetString() != "stop") throw new PlanException(name + " 返回不完整，已保留原稿。");
        var text = choice.GetProperty("message").GetProperty("content").GetString();
        return !string.IsNullOrWhiteSpace(text) ? text : throw new PlanException(name + " 未返回文字。");
    }
}
