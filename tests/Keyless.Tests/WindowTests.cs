using Keyless.Core;

namespace Keyless.Tests;

public sealed class WindowTests
{
    [Fact]
    public void OnsetAndTailAreRetainedWithoutDuplicatingThePreviousPhrase()
    {
        var window = new AudioWindow(8);
        window.Add([1, 2, 3, 4, 5, 6, 7]);
        Assert.Equal([1f, 2, 3, 4, 5], window.Take(2, 2, 3, 1));
        window.Add([8, 9, 10, 11]);
        Assert.Equal([6f, 7, 8, 9, 10, 11], window.Take(7, 3, 4, 4));
        Assert.Empty(window.Take(8, 3, 2, 0));
    }

    [Fact]
    public void OldAudioIsDiscardedAndLongSilenceUsesFixedSpace()
    {
        var window = new AudioWindow(5);
        for (int i = 0; i < 1000; ++i) window.Add([1, 2, 3, 4]);
        Assert.Equal(4000, window.End);
        Assert.Equal([4f, 1, 2, 3, 4], window.Take(3999, 1, 500, 100));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(5)]
    public void ResetDiscardsPreviousSessionEvenAfterWrap(int batches)
    {
        var ring = new AudioWindow(6);
        for (int i = 0; i < batches; i++) ring.Add([1, 2, 3]);
        Assert.NotEmpty(ring.Take(0, batches * 3, 0, 0));
        ring.Reset();
        Assert.Equal(0, ring.End);
        Assert.Empty(ring.Take(0, 10, 4, 4));
        ring.Add([7, 8]);
        Assert.Equal([7f, 8f], ring.Take(0, 2, 100, 100));
    }

    [Theory]
    [InlineData("中英文 123 🙂", true)]
    [InlineData("", false)]
    [InlineData(" ", false)]
    [InlineData("文本\n", false)]
    [InlineData("回车\r继续", false)]
    [InlineData("\t", false)]
    [InlineData("\u001B", false)]
    [InlineData("\u2028", false)]
    public void AutomaticTypingNeverSendsControls(string input, bool allowed) =>
        Assert.Equal(allowed, TextDelivery.CanType(input));

    [Fact]
    public void OversizedOutputStaysInPreview() =>
        Assert.False(TextDelivery.CanType(new string('好', 2049)));
}
