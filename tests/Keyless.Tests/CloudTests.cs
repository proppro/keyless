using System.Net;
using System.Text;
using Keyless.Core;

namespace Keyless.Tests;

public sealed class CloudTests
{
    private sealed class Receiver(string response, HttpStatusCode status = HttpStatusCode.OK) : HttpMessageHandler
    {
        public int Calls;
        public byte[] Wave = [];
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            ++Calls;
            Assert.Equal(HttpMethod.Post, request.Method);
            Assert.Equal("https://api.openai.com/v1/audio/transcriptions", request.RequestUri?.AbsoluteUri);
            Assert.Equal("Bearer test-key", request.Headers.Authorization?.ToString());
            var body = Assert.IsType<MultipartFormDataContent>(request.Content).ToArray();
            Assert.Equal(2, body.Length);
            Assert.Equal("gpt-transcribe", await body[0].ReadAsStringAsync(token));
            Assert.Equal("audio/wav", body[1].Headers.ContentType?.MediaType);
            Wave = await body[1].ReadAsByteArrayAsync(token);
            return new(status) { Content = new StringContent(response) };
        }
    }

    private static async IAsyncEnumerable<float[]> Samples(Action? beforeRelease = null)
    {
        yield return [-1, 0, .5f, 1f];
        await Task.Yield();
        yield return [.25f];
        beforeRelease?.Invoke();
    }

    [Fact]
    public async Task OpenAiUploadsOnlyTheFinishedWavNeverAPersonalDictionary()
    {
        var stub = new Receiver("""{"text":"  无键今天上线。 ","languages":["zh"]}""");
        using var client = new HttpClient(stub);
        var api = new OpenAiSpeech("test-key", client);
        var result = await api.TranscribeAsync(Samples(() => Assert.Equal(0, stub.Calls)),
            new Preferences { Words = [new("私人", "私密")] }, WritingStyle.Natural, _ => Assert.Fail(), default);
        Assert.Equal("无键今天上线。", result);
        Assert.Equal(1, stub.Calls);
        Assert.Equal(54, stub.Wave.Length);
        Assert.Equal("RIFF", Encoding.ASCII.GetString(stub.Wave, 0, 4));
        Assert.Equal("WAVEfmt ", Encoding.ASCII.GetString(stub.Wave, 8, 8));
        Assert.Equal(46, BitConverter.ToInt32(stub.Wave, 4));
        Assert.Equal(1, BitConverter.ToInt16(stub.Wave, 22));
        Assert.Equal(16000, BitConverter.ToInt32(stub.Wave, 24));
        Assert.Equal(16, BitConverter.ToInt16(stub.Wave, 34));
        Assert.Equal(10, BitConverter.ToInt32(stub.Wave, 40));
        Assert.Equal(short.MinValue, BitConverter.ToInt16(stub.Wave, 44));
        Assert.Equal(short.MaxValue, BitConverter.ToInt16(stub.Wave, 50));
    }

    [Theory]
    [InlineData(401, "secret")]
    [InlineData(429, "secret")]
    [InlineData(302, "secret")]
    [InlineData(200, "{}")]
    [InlineData(200, "not-json")]
    [InlineData(200, "{\"text\":false}")]
    public async Task ServerErrorsDoNotRetryOrLeakProviderResponses(int code, string error)
    {
        var stub = new Receiver(error, (HttpStatusCode)code);
        using var client = new HttpClient(stub);
        var api = new OpenAiSpeech("test-key", client);
        var ex = await Assert.ThrowsAsync<SpeechApiException>(() =>
            api.TranscribeAsync(Samples(), new(), WritingStyle.Natural, _ => { }, default));
        Assert.DoesNotContain("secret", ex.Message);
        Assert.DoesNotContain("test-key", ex.Message);
        Assert.Equal(1, stub.Calls);
    }

    [Fact]
    public async Task StopBeforeUploadSendsNothing()
    {
        var stub = new Receiver("{}");
        using var client = new HttpClient(stub);
        using var stop = new CancellationTokenSource();
        var api = new OpenAiSpeech("test-key", client);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            api.TranscribeAsync(Samples(stop.Cancel), new(), WritingStyle.Chat, _ => { }, stop.Token));
        Assert.Empty(await api.TranscribeAsync(AsyncEnumerable.Empty<float[]>(), new(), WritingStyle.Chat, _ => { }, default));
        Assert.Equal(0, stub.Calls);
    }

    [Fact]
    public void HoldingRightCtrlStartsOnceReleaseEndsOnce()
    {
        var button = new RightControlGesture();
        Assert.Equal(HoldAction.None, button.Update(false, false, true, 0));
        Assert.Equal(HoldAction.None, button.Update(true, false, true, 10));
        Assert.Equal(HoldAction.None, button.Update(true, false, true, 110));
        Assert.Equal(HoldAction.Start, button.Update(true, false, true, 185));
        Assert.Equal(HoldAction.None, button.Update(true, false, true, 2500));
        Assert.Equal(HoldAction.Finish, button.Update(false, false, true, 2510));
        Assert.Equal(HoldAction.None, button.Update(false, false, true, 2540));
    }

    [Fact]
    public void QuickTapChordsAndHeldKeyOnStartupCannotArmTheMicrophone()
    {
        var button = new RightControlGesture();
        foreach (var (down, chord, at) in new[] { (true,false,0), (true,false,500), (false,false,520),
            (true,false,530), (false,false,550), (true,false,600), (true,true,690),
            (true,false,900), (false,false,950) })
            Assert.Equal(HoldAction.None, button.Update(down, chord, true, at));
        button.Update(true, false, true, 1000);
        Assert.Equal(HoldAction.Start, button.Update(true, false, true, 1200));
        Assert.Equal(HoldAction.Cancel, button.Update(true, true, true, 1300));
        Assert.Equal(HoldAction.None, button.Update(true, false, true, 2000));
    }
}
