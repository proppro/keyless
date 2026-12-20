using Keyless.Core;

namespace Keyless.Tests;

public class AutomaticWritingTests
{
    [Theory]
    [InlineData("嗯，那个，这个项目我们我们明天再看。", "这个项目我们明天再看。")]
    [InlineData("嗯。", "嗯。")]
    [InlineData("首先，确认需求，其次，补充测试，最后，发布新版。", "1. 确认需求\n2. 补充测试\n3. 发布新版。")]
    [InlineData("首先确认需求，然后补充测试，最后发布新版。", "1. 确认需求\n2. 补充测试\n3. 发布新版。")]
    [InlineData("我说的是“嗯，我们我们试试”。", "我说的是“嗯，我们我们试试”。")]
    [InlineData("收到，明天见。", "收到，明天见。")]
    [InlineData("第一天检查，第二天确认。", "第一天检查，第二天确认。")]
    [InlineData("明天不发布，预算 1,200.50 元。", "明天不发布，预算 1,200.50 元。")]
    [InlineData("第一，修复输入，第二，优化设置，第三，更新说明。", "1. 修复输入\n2. 优化设置\n3. 更新说明。")]
    [InlineData("今天有两件事，第一点是修复输入，第二点是更新说明。", "今天有两件事：\n1. 修复输入\n2. 更新说明。")]
    [InlineData("已完成：修复登录，待办：更新文档，风险：时间不足。", "已完成：修复登录\n待办：更新文档\n风险：时间不足。")]
    [InlineData("前端，优化设置。后端，修复登录。", "前端：优化设置。\n后端：修复登录。")]
    [InlineData("修复登录，优化设置，更新文档。", "• 修复登录\n• 优化设置\n• 更新文档。")]
    [InlineData("购物清单：牛奶、面包、苹果。", "购物清单：\n• 牛奶\n• 面包\n• 苹果。")]
    [InlineData("第一，别改数字，第三，保留 API。", "第一，别改数字，第三，保留 API。")]
    [InlineData("“第一，看看，第二，确认”。", "“第一，看看，第二，确认”。")]
    public void AutoFormat(string original, string expected)
    {
        var text = AutomaticWriting.Apply(original, new());
        Assert.Equal(expected, text);
        Assert.Equal(text, AutomaticWriting.Apply(text, new()));
        Assert.Equal(original, AutomaticWriting.Apply(original, new() { Mode = DictationMode.Original }));
    }

    [Fact]
    public void ParagraphsAndPreferences()
    {
        var paragraph = string.Concat(Enumerable.Repeat("本次更新需要保留原来的设置，也要检查不同窗口下的输入情况。", 6));
        string next = AutomaticWriting.Apply(paragraph, new());
        Assert.Contains("\n\n", next);
        Assert.Equal(paragraph, next.Replace("\n", ""));
        Assert.Equal(paragraph, AutomaticWriting.Apply(paragraph, new() { SplitParagraphs = false }));
        const string items = "第一，开发，第二，测试。";
        Assert.Equal(items, AutomaticWriting.Apply(items, new() { GroupLists = false }));
        Assert.Equal("嗯，我想试试。", AutomaticWriting.Apply("嗯，我想试试。", new() { SimplifySpeech = false }));
    }

    [Fact]
    public void SeparateTextFromKeyEvents()
    {
        Assert.True(TextDelivery.CanPaste("甲\r\n乙\n丙"));
        Assert.True(TextDelivery.CanPaste(new string('字', 2600)));
        Assert.False(TextDelivery.CanType("甲\n乙"));
        Assert.False(TextDelivery.CanPaste("甲\t乙"));
        Assert.False(TextDelivery.CanPaste("甲\0乙"));
        Assert.False(TextDelivery.CanPaste("甲\uD800乙"));
        Assert.True(PersonalAI.SafeLayout("明天检查。暂时不发布。", "明天检查。\n暂时不发布。"));
        Assert.False(PersonalAI.SafeLayout("明天检查。暂时不发布。", "明天检查。\n暂时发布。"));
    }

    [Fact]
    public void AutomaticPasteNeedsStableIdentity()
    {
        var field = new DictationField(FieldKind.Opaque, [5], FieldFocus.Focused);
        Assert.True(field.SupportsAutoPaste(field, "Weixin"));
        Assert.True(field.SupportsAutoPaste(field, "Codex"));
        Assert.False(field.SupportsAutoPaste(field, "WindowsTerminal"));
        Assert.False(field.SupportsAutoPaste(field with { Kind = FieldKind.Password }, "QQ"));
        Assert.False(field.SupportsAutoPaste(field with { Id = [8] }, "QQ"));
        Assert.False(field.SupportsAutoPaste(field with { Focus = FieldFocus.UnfocusedContainer }, "QQ"));
    }
}
