using System.Buffers.Binary;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;

namespace Keyless.Core;

public interface ISpeechApi
{
    Task<string> TranscribeAsync(IAsyncEnumerable<float[]> frames, Preferences prefs, WritingStyle style,
        Action<string> preview, CancellationToken token);
}

/// <summary>One bounded in-memory WAV per utterance. The API receives nothing until release.</summary>
public sealed class OpenAiSpeech : ISpeechApi
{
    private static readonly HttpClient Shared = new(new HttpClientHandler
    {
        AllowAutoRedirect = false, UseCookies = false
    }) { Timeout = TimeSpan.FromSeconds(30), MaxResponseContentBufferSize = 256 * 1024 };
    private readonly HttpClient _client;
    private readonly string _key;

    public OpenAiSpeech(string key) : this(key, Shared) { }

    internal OpenAiSpeech(string key, HttpClient client)
    {
        _key = OnlinePolish.CheckKey(key);
        _client = client;
    }

    public async Task<string> TranscribeAsync(IAsyncEnumerable<float[]> frames, Preferences prefs, WritingStyle style,
        Action<string> preview, CancellationToken token)
    {
        // Keep full capture buffers off the managed heap between utterances.
        const int header = 44;
        const int rate = DictationTiming.SampleRate;
        const int maxBytes = 2 * rate * (DictationTiming.RecordingSeconds + 1);
        using var audio = new MemoryStream(64 * 1024);
        audio.Position = header;
        var pcm = new byte[4096];
        try
        {
            await foreach (var frame in frames.WithCancellation(token).ConfigureAwait(false))
            {
                token.ThrowIfCancellationRequested();
                if (frame.Length > (maxBytes + header - audio.Position) / 2)
                    throw new InvalidOperationException("这段听写过长，请分段重试。");
                for (int offset = 0; offset < frame.Length; offset += pcm.Length / 2)
                {
                    var count = Math.Min(pcm.Length / 2, frame.Length - offset);
                    for (int i = 0; i < count; i++)
                        BinaryPrimitives.WriteInt16LittleEndian(pcm.AsSpan(2 * i),
                            (short)Math.Clamp((int)(frame[offset + i] * 32768), short.MinValue, short.MaxValue));
                    audio.Write(pcm, 0, count * 2);
                }
            }
            token.ThrowIfCancellationRequested();
            if (audio.Length <= header) return "";
            int bytes = checked((int)audio.Length - header);
            audio.Position = 0;
            using (var writer = new BinaryWriter(audio, System.Text.Encoding.UTF8, leaveOpen: true))
            {
                writer.Write("RIFF"u8);
                writer.Write(bytes + header - 8);
                writer.Write("WAVEfmt "u8);
                writer.Write(16);
                writer.Write((short)1);
                writer.Write((short)1);
                writer.Write(rate);
                writer.Write(rate * 2);
                writer.Write((short)2);
                writer.Write((short)16);
                writer.Write("data"u8);
                writer.Write(bytes);
            }
            using var request = new HttpRequestMessage(HttpMethod.Post, "https://api.openai.com/v1/audio/transcriptions");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _key);
            var body = new MultipartFormDataContent();
            request.Content = body;
            body.Add(new StringContent("gpt-transcribe"), "model");
            var file = new ByteArrayContent(audio.GetBuffer(), 0, checked((int)audio.Length));
            file.Headers.ContentType = new MediaTypeHeaderValue("audio/wav");
            body.Add(file, "file", "voice.wav");
            using var response = await _client.SendAsync(request, token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
                throw new SpeechApiException(response.StatusCode switch
                {
                    HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized => "请检查 OpenAI 密钥和语音接口权限。",
                    HttpStatusCode.TooManyRequests => "OpenAI 额度不足或请求过于频繁。",
                    _ => "OpenAI 识别失败，请检查服务和模型权限。"
                });
            using var json = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(token).ConfigureAwait(false));
            var text = json.RootElement.GetProperty("text").GetString()?.Trim();
            if (text is null || text.Length > 16000 || text.Any(c => char.IsControl(c) && c is not ('\r' or '\n' or '\t')))
                throw new InvalidDataException();
            token.ThrowIfCancellationRequested();
            return text;
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or InvalidDataException
            or KeyNotFoundException or OperationCanceledException or InvalidOperationException)
        {
            token.ThrowIfCancellationRequested();
            throw new SpeechApiException("未收到有效听写结果，请检查网络和 API 设置。");
        }
        finally
        {
            Array.Clear(pcm);
            Array.Clear(audio.GetBuffer());
        }
    }
}

public sealed class SpeechApiException(string message) : Exception(message);
