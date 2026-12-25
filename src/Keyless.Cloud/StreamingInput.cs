using System.Runtime.InteropServices;
using System.Windows.Automation;
using System.Windows.Automation.Text;
using Keyless.Core;
using static System.Windows.Automation.Text.TextPatternRangeEndpoint;

namespace Keyless.App.Native;

internal sealed partial class InputTarget
{
    internal sealed partial class DictationTarget
    {
        private Task<int?>? _anchor;
        private string _streamed = "";
        private bool _paused, _hold;
        private string _processName = "";

        private static bool IsTerminal(string process) => process.ToLowerInvariant() is
            "windowsterminal" or "openconsole" or "conhost" or "cmd" or "powershell" or "pwsh" or
            "mintty" or "wezterm-gui" or "alacritty";

        private bool RightCtrlOnly() => _hold && Hotkeys.IsDown(0xA3) && !Hotkeys.IsDown(0xA2) &&
            !Hotkeys.IsDown(0x10) && !Hotkeys.IsDown(0x12) && !Hotkeys.IsDown(0x5B) && !Hotkeys.IsDown(0x5C);

        private bool Active() => _armed && !Moved && !Protected && _window == GetForegroundWindow() &&
            _focus != 0 && FocusOf(_thread) == _focus;

        internal void StartStreaming(bool held)
        {
            if (_field is not { Kind: FieldKind.Editable, Id.Length: > 0 } || _foregroundHook == 0 ||
                _focusHook == 0 || !Active()) return;
            _processName = ApplicationName(_window);
            if (IsTerminal(_processName)) return;
            _hold = held;
            // Capture the caret independently of the network, without delaying audio.
            _anchor = AnchorAsync();
        }

        private async Task<int?> AnchorAsync()
        {
            try
            {
                return await Task.Run(() => Locate("", null)?.Offset).WaitAsync(TimeSpan.FromMilliseconds(600));
            }
            catch (Exception) { return null; }
        }

        private sealed record SpanAtCaret(TextPattern Pattern, TextPatternRange Range, int Offset);

        // Count character units without fetching surrounding text. A selection,
        // unbounded offset or ambiguous provider falls back to one-shot delivery.
        private SpanAtCaret? Locate(string previous, int? anchor)
        {
            if (!Active()) return null;
            var field = FocusedControl(_focus);
            if (field == null || !field.Current.HasKeyboardFocus || !field.Current.IsEnabled ||
                field.GetCurrentPropertyValue(AutomationElement.IsPasswordProperty, true) is not false ||
                !_field.Id.AsSpan().SequenceEqual(field.GetRuntimeId()) || !BelongsToWindow(field)) return null;
            var type = field.Current.ControlType;
            // Chromium exposes nested contenteditable (including ProseMirror)
            // as a Group even when the focused element is itself editable.
            if (type != ControlType.Edit && type != ControlType.Document && type != ControlType.Group) return null;
            if (field.TryGetCurrentPattern(ValuePattern.Pattern, out var value) && ((ValuePattern)value).Current.IsReadOnly)
                return null;
            if (!field.TryGetCurrentPattern(TextPattern.Pattern, out var pattern)) return null;
            var tp = (TextPattern)pattern;
            if (tp.SupportedTextSelection == SupportedTextSelection.None) return null;
            var selection = tp.GetSelection();
            if (selection.Length != 1 || selection[0].CompareEndpoints(Start, selection[0], End) != 0 ||
                selection[0].GetAttributeValue(TextPattern.IsReadOnlyAttribute) is true) return null;
            var range = selection[0];
            var before = range.Clone();
            int position = -before.MoveEndpointByUnit(Start, TextUnit.Character, -32768);
            if (position >= 32768 || before.CompareEndpoints(Start, tp.DocumentRange, Start) != 0) return null;
            if (anchor is int origin)
            {
                int units = position - origin;
                if (units < 0 || units > previous.Length || (units == 0) != (previous.Length == 0)) return null;
                if (units > 0 && (range.MoveEndpointByUnit(Start, TextUnit.Character, -units) != -units ||
                    range.GetText(previous.Length + 1) != previous)) return null;
            }
            return Active() ? new(tp, range, position) : null;
        }

        // Selection is a mutation. Always join it before returning, even on cancel.
        private async Task<bool> VerifyAsync(string next, CancellationToken token)
        {
            if (_anchor == null || await _anchor is not int origin || !Active()) return false;
            var previous = _streamed;
            try
            {
                var span = await Task.Run(() => Locate(previous, origin), token)
                    .WaitAsync(TimeSpan.FromMilliseconds(700), token);
                if (span == null || !Active()) return false;
                if (previous.Length == 0 || next.StartsWith(previous, StringComparison.Ordinal)) return true;
                return await Task.Run(async () =>
                {
                    var caret = span.Pattern.GetSelection();
                    if (caret.Length != 1 || caret[0].CompareEndpoints(Start, caret[0], End) != 0 ||
                        caret[0].CompareEndpoints(Start, span.Range, End) != 0 ||
                        span.Range.GetText(previous.Length + 1) != previous || !Active() || token.IsCancellationRequested)
                        return false;
                    span.Range.Select();
                    // Chromium acknowledges selection asynchronously. Poll its
                    // state only, never repeat the select or send unverified input.
                    for (int i = 0; i < 10 && Active(); i++)
                    {
                        if (i > 0) await Task.Delay(20, token);
                        var selected = span.Pattern.GetSelection();
                        if (selected.Length != 1) return false;
                        if (selected[0].Compare(span.Range))
                            return selected[0].GetText(previous.Length + 1) == previous && Active();
                        if (selected[0].CompareEndpoints(Start, selected[0], End) != 0 ||
                            selected[0].CompareEndpoints(Start, span.Range, End) != 0) return false;
                    }
                    return false;
                }, token);
            }
            catch (Exception ex) { Trace($"stream check={ex.GetType().Name}"); return false; }
        }

        private string Delta(string text) => text.StartsWith(_streamed, StringComparison.Ordinal)
            ? text[_streamed.Length..] : text;

        internal async Task PreviewAsync(string text, bool paste, CancellationToken token)
        {
            text = text.TrimEnd();
            if (_paused || _anchor == null || text == _streamed || !TextDelivery.CanPaste(text) ||
                !Active() || ModifiersHeld() && !RightCtrlOnly()) return;
            try
            {
                if (!await VerifyAsync(text, token)) { _paused = true; return; }
                var delta = Delta(text);
                bool clipboard = paste || DictationField.PrefersPaste(_processName) || !TextDelivery.CanType(delta);
                var result = await SubmitAsync(delta, clipboard, !paste, token, Active, preview: true);
                if (result == DeliveryResult.Inserted) _streamed = text;
                else
                {
                    _paused = true;
                    if (result == DeliveryResult.Incomplete) _moved = true;
                }
            }
            catch (Exception ex)
            {
                _paused = true;
                Trace($"stream={ex.GetType().Name}");
            }
        }

        internal async Task RollbackAsync()
        {
            if (_attempted || _streamed.Length == 0 || !Active()) return;
            for (int i = 0; i < 40 && ModifiersHeld() && Active(); i++) await Task.Delay(20);
            if (ModifiersHeld() || !await VerifyAsync("", default) || !Active() || ModifiersHeld()) return;
            // Only delete a freshly verified selection, never guess a backspace count.
            Input[] delete = [new() { Type = 1, Key = 0x2E, Flags = 1 }, new() { Type = 1, Key = 0x2E, Flags = 3 }];
            if (SendInput(2, delete, Marshal.SizeOf<Input>()) == 1)
                SendInput(1, delete[1..], Marshal.SizeOf<Input>());
        }
    }
}
