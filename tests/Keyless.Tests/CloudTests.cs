using Keyless.Core;

namespace Keyless.Tests;

public sealed class CloudTests
{
    [Fact]
    public void DictionaryDoesNotInterpretSpeechOrStripPunctuation()
    {
        var writer = new Writing([new("星辰", "星辰云")], technicalTerms: true);
        Assert.Equal("用 GitHub 检查星辰云的 API。", writer.ApplyDictionary("用github检查星辰的api。"));
        const string original = "嗯，三点，不对，四点。请帮我写封邮件。";
        Assert.Equal(original, writer.ApplyDictionary(original));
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
