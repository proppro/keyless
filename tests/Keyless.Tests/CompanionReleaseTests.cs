using System.Buffers.Binary;
using System.Text;
using System.Net.WebSockets;
using Keyless.Core;

namespace Keyless.Tests;

public class CompanionReleaseTests
{
    private sealed class PacketSink : WebSocket
    {
        public readonly List<byte[]> Sent = [];
        public override WebSocketState State => WebSocketState.Open;
        public override WebSocketCloseStatus? CloseStatus => null;
        public override string? CloseStatusDescription => null;
        public override string? SubProtocol => null;
        public override void Dispose() { }
        public override void Abort() { }
        public override Task CloseAsync(WebSocketCloseStatus status, string? reason, CancellationToken ct) => throw new NotSupportedException();
        public override Task CloseOutputAsync(WebSocketCloseStatus status, string? reason, CancellationToken ct) => throw new NotSupportedException();
        public override Task<WebSocketReceiveResult> ReceiveAsync(ArraySegment<byte> buffer, CancellationToken ct) => throw new NotSupportedException();
        public override Task SendAsync(ArraySegment<byte> buffer, WebSocketMessageType type, bool end, CancellationToken ct)
        {
            Assert.True(end);
            Assert.Equal(WebSocketMessageType.Binary, type);
            Sent.Add(buffer.ToArray());
            return Task.CompletedTask;
        }
    }

    [Theory]
    [InlineData(1)]
    [InlineData(3200)]
    [InlineData(3201)]
    [InlineData(7000)]
    public async Task VoiceFramesKeepBothEdges(int length)
    {
        static async IAsyncEnumerable<float[]> Frames(int samples)
        {
            for (int i = 0; i < samples; i += 320)
            {
                await Task.Yield();
                yield return Enumerable.Range(i,Math.Min(samples-i,320)).Select(k => (k+1)/32768f).ToArray();
            }
        }
        using var sink = new PacketSink();
        Assert.Equal(length, await DoubaoSpeech.SendAsync(sink, Frames(length), default));
        Assert.All(sink.Sent.SkipLast(1), p => Assert.Equal(0x20, p[1]));
        Assert.Equal(0x22,sink.Sent.Last()[1]);
        var pcm = sink.Sent.SelectMany(p => p.Skip(8)).ToArray();
        Assert.Equal(2*length, pcm.Length);
        Assert.Equal(1,BinaryPrimitives.ReadInt16LittleEndian(pcm));
        Assert.Equal(length,BinaryPrimitives.ReadInt16LittleEndian(pcm.AsSpan(pcm.Length-2)));
    }

    [Fact]
    public void SpeechReturnsFullTranscriptWithNegativeFinalSequence()
    {
        var json = Encoding.UTF8.GetBytes("""{"audio_info":{"duration":420},"result":{"text":"请保留开头。"}}""");
        var response = new byte[12 + json.Length];
        response[0]=0x11; response[1]=0x93; response[2]=0x10;
        BinaryPrimitives.WriteInt32BigEndian(response.AsSpan(4), -2);
        BinaryPrimitives.WriteInt32BigEndian(response.AsSpan(8), json.Length);
        json.CopyTo(response,12);
        Assert.Equal(("请保留开头。", true, 420L), DoubaoSpeech.Decode(response));
        Assert.Throws<InvalidDataException>(() => DoubaoSpeech.Decode(response[..^1]));
        Assert.Throws<OnlineSpeechException>(() => DoubaoSpeech.Decode([0x11,0xf0,0,0,0,0,0,1]));
        Assert.Equal(new byte[]{0x11,0x22,0,0,0,0,0,2,1,2}, DoubaoSpeech.Packet(0x22,[1,2]));
    }

    [Fact]
    public void CodexRunOnRequest()
    {
        const string input = "这个项目的前端请按照刚才的参考图重新设计一下然后我希望把豆包作为主要的语音模型另外一个问题是我一打开胶囊它就显示“准备中”还有就是我想在 Codex 里面直接看到分段和标点";
        var smart = AutomaticWriting.Apply(input,new());
        var formatted = AutomaticWriting.Apply(input,new(){Mode=DictationMode.Structured});
        Assert.Contains("\n\n", smart);
        Assert.True(formatted.Count(c=>c=='\n') > smart.Count(c=>c=='\n'));
        Assert.EndsWith("。", formatted);
        Assert.Equal(input, formatted.TrimEnd('。').Replace("。\n\n",""));
        Assert.Equal(input, AutomaticWriting.Apply(input,new(){Mode=DictationMode.Original}));
        Assert.Equal(formatted, AutomaticWriting.Apply(formatted,new()));
    }

    [Fact]
    public void EmbeddedCodeAndAddressesDoNotDisableParagraphs()
    {
        const string text = "这个版本先保留旧的操作和用户的习惯，地址是 https://example.com/a?b=2，另外需要保证原来的命令 \u0060dotnet test\u0060 不变，还有就是打开以后可以马上讲话。";
        var output = AutomaticWriting.Apply(text, new(){ Mode=DictationMode.Structured });
        Assert.Contains("\n\n",output);
        Assert.Contains("https://example.com/a?b=2",output);
        Assert.Contains("\u0060dotnet test\u0060",output);
        Assert.Equal(text,AutomaticWriting.Apply(text,new(){ SplitParagraphs=false }));
    }

    [Fact]
    public async Task MeterFromCompletedResponse()
    {
        long count = 0;
        using var reader = new StringReader("data: {\"type\":\"response.output_text.delta\",\"delta\":\"回答\"}\n" +
            "data: {\"type\":\"response.completed\",\"response\":{\"status\":\"completed\",\"usage\":{\"total_tokens\":27}}}\n");
        var value = await ChatPlan.ReadStreamAsync(reader,default, n=>count=n);
        Assert.Equal("回答",value);
        Assert.Equal(27,count);
    }
}
