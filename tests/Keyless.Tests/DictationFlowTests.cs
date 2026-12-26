using System.Text.Json;
using Keyless.Core;

namespace Keyless.Tests;

public class DictationFlowTests
{
    [Theory]
    [InlineData("请看一下，并且。帮我修改。但是。不要删内容。", "请看一下，并且帮我修改。但是不要删内容。")]
    [InlineData("还是因为。豆包和千问没有共通吗。", "还是因为豆包和千问没有共通吗？")]
    [InlineData("如果是长文排版。它应该能自动分辨吧。", "如果是长文排版，它应该能自动分辨吧。")]
    [InlineData("我感觉他俩。不应该差距这么大。", "我感觉他俩不应该差距这么大。")]
    [InlineData("为什么没有流式显示文字呢。", "为什么没有流式显示文字呢？")]
    [InlineData("我不知道为什么没有输入。", "我不知道为什么没有输入。")]
    [InlineData("不。要完整保留。输入的字是“并且。”", "不。要完整保留。输入的字是“并且。”")]
    [InlineData("版本 1.2.3。明天不发布。", "版本 1.2.3。明天不发布。")]
    public void FixPausesWithoutChangingFacts(string source, string expected)
    {
        Assert.Equal(expected, DictationPunctuation.Repair(source));
        Assert.Equal(source, AutomaticWriting.Apply(source, new() { Mode = DictationMode.Original }));
    }

    [Fact]
    public void LongLayoutDoesNotCutBeforeAConjunctionJustToFillALine()
    {
        const string source = "请帮我检查一下在客户端输入的时候能不能马上看到语音识别的结果，并且保留所有的专有名词，但是不要改动原来的功能。还有一个问题是希望优化设置页面。";
        string result = AutomaticWriting.Apply(source, new() { Mode = DictationMode.Structured });
        Assert.Contains("\n\n还有一个问题", result);
        Assert.Contains("，并且", result);
        Assert.Contains("，但是", result);
        Assert.Equal(source, result.Replace("\n", ""));
    }

    [Fact]
    public void FixOnlyProseInMixedDictation()
    {
        const string input = "请保留“并且。”，但是。需要分段。\r\n版本 `1.2.3`，并且。不要改 https://example.org/a.b。";
        Assert.Equal("请保留“并且。”，但是需要分段。\r\n版本 `1.2.3`，并且不要改 https://example.org/a.b。",
            AutomaticWriting.Apply(input, new()));
    }

    [Fact]
    public void SpeechProvidersUseTheSameApprovedNamesAndRespectVerbatim()
    {
        var prefs = new Preferences { SharedNames = ["CloudBird"], Words = [new("误听", "PrivateName")] };
        var qwen = new QwenRealtime("ws-123", "demo", false);
        using var request = JsonDocument.Parse(DoubaoSpeech.Configuration(prefs, WritingStyle.Natural));
        using var corpus = JsonDocument.Parse(request.RootElement.GetProperty("request").GetProperty("corpus").GetProperty("context").GetString()!);
        var words = corpus.RootElement.GetProperty("hotwords").EnumerateArray().Select(x => x.GetProperty("word").GetString()).ToArray();
        Assert.Equal(qwen.Hotwords(prefs, WritingStyle.Natural).Keys, words);
        Assert.Contains("CloudBird", words);
        Assert.DoesNotContain("PrivateName", words);
        using var literal = JsonDocument.Parse(DoubaoSpeech.Configuration(prefs, WritingStyle.Verbatim));
        Assert.False(literal.RootElement.GetProperty("request").TryGetProperty("corpus", out _));
    }
}
