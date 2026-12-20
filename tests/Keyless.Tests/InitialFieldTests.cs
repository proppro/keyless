using Keyless.Core;

namespace Keyless.Tests;

public sealed class InitialFieldTests
{
    private static readonly DictationField Pane = new(FieldKind.Opaque, [1, 0], FieldFocus.UnfocusedContainer);
    private static readonly DictationField Editor = new(FieldKind.Editable, [1, 1], FieldFocus.Focused);

    [Fact]
    public void RendererPaneThenTwoMatchingReadsBindTheEditor()
    {
        var state = new InitialField();
        Assert.True(Pane.Pending);
        Assert.False(Editor.Pending);
        Assert.False(new DictationField(FieldKind.Opaque, [1], FieldFocus.Focused).Pending);
        state.Observe(Pane);
        state.Observe(Editor);
        Assert.Null(state.Resolved);
        state.Observe(Editor with { Id = [1, 1] });
        Assert.True(state.Resolved?.CanDeliver(Editor, false));
        Assert.False(state.Resolved?.CanDeliver(Editor with { Id = [1, 2] }, true));
        Assert.False(state.Changed);
    }

    [Fact]
    public void ChangingEditorsDuringAcquisitionCannotBecomeValidAgain()
    {
        var state = new InitialField();
        state.Observe(Editor);
        state.Observe(Pane);
        state.Observe(Editor with { Id = [1, 2] });
        state.Observe(Editor);
        Assert.True(state.Changed);
        Assert.Null(state.Resolved);
    }

    [Theory]
    [InlineData(FieldKind.ReadOnly)]
    [InlineData(FieldKind.Password)]
    [InlineData(FieldKind.Unavailable)]
    public void NegativeEvidenceCannotBeUpgraded(FieldKind kind)
    {
        var state = new InitialField();
        state.Observe(Editor);
        state.Observe(new(kind, [1, 1]));
        state.Observe(Editor);
        Assert.Equal(kind, state.Resolved?.Kind);
        Assert.False(state.Resolved?.CanDeliver(Editor, true));
    }

    [Fact]
    public void MissingIdentityOrFocusCannotAuthorizeRebinding()
    {
        foreach (var sample in new[] { Editor with { Id = null }, Editor with { Focus = FieldFocus.Unknown },
                     new DictationField(FieldKind.Opaque, [1, 1]) })
        {
            var state = new InitialField();
            state.Observe(sample);
            state.Observe(Editor);
            state.Observe(Editor);
            Assert.True(state.Changed);
            Assert.Null(state.Resolved);
        }
    }
}
