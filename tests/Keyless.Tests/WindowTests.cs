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
