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
        internal bool HasPreview => _streamed.Length != 0;
        internal string StreamStatus { get; private set; } = "输入框未提供可验证光标";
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
            if (IsTerminal(_processName)) { StreamStatus = "终端保护"; return; }
            StreamStatus = "未收到中间结果";
            _hold = held;
            // Capture the caret independently of the network, without delaying audio.
            _anchor = AnchorAsync();
        }

        private async Task<int?> AnchorAsync()
        {
            try
            {
                // Electron may expose the text provider a few frames after focus.
                // Retry only the initial read, never re-anchor after a write.
                for (int i = 0; i < 4 && Active(); i++)
                {
                    if (i > 0) await Task.Delay(55 * i);
                    try
                    {
                        var offset = await Task.Run(() => Locate("", null)?.Offset).WaitAsync(TimeSpan.FromMilliseconds(1200));
                        if (offset != null) return offset;
                    }
                    catch (Exception e) when (e is ElementNotAvailableException or COMException or InvalidOperationException) { }
                }
                StreamStatus = "输入框未提供可验证光标";
                return null;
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
            if (type != ControlType.Edit && type != ControlType.Document && type != ControlType.Group &&
                type != ControlType.Custom && type != ControlType.Pane) return null;
            if (field.TryGetCurrentPattern(ValuePattern.Pattern, out var value) && ((ValuePattern)value).Current.IsReadOnly)
                return null;
            // Some editors expose selection only through their document provider.
            // Require an editable focused child and a range enclosed by that exact child.
            bool inherited = !field.TryGetCurrentPattern(TextPattern.Pattern, out var pattern);
            if (inherited)
            {
                var parent = field;
                for (int i = 0; i < 5; i++)
                {
                    parent = TreeWalker.RawViewWalker.GetParent(parent);
                    if (parent == null || !BelongsToWindow(parent) || parent.Current.IsPassword) return null;
                    if (parent.TryGetCurrentPattern(TextPattern.Pattern, out pattern)) break;
                }
            }
            if (pattern is not TextPattern tp) return null;
            var selection = tp.GetSelection();
            if (selection.Length != 1 || selection[0].CompareEndpoints(Start, selection[0], End) != 0 ||
                selection[0].GetAttributeValue(TextPattern.IsReadOnlyAttribute) is true) return null;
            var range = selection[0];
            var boundary = tp.DocumentRange;
            if (inherited)
            {
                boundary = tp.RangeFromChild(field);
                if (boundary == null || range.CompareEndpoints(Start, boundary, Start) < 0 ||
                    range.CompareEndpoints(End, boundary, End) > 0 ||
                    range.GetAttributeValue(TextPattern.IsReadOnlyAttribute) is not false) return null;
            }
            var before = range.Clone();
            // Keep the origin relative to the provider to detect document changes.
            int position = -before.MoveEndpointByUnit(Start, TextUnit.Character, -32768);
            if (position >= 32768 || before.CompareEndpoints(Start, tp.DocumentRange, Start) != 0) return null;
            if (anchor is int origin)
            {
                int units = position - origin;
                if (inherited && units > 0 && !InBounds(range.Clone(), boundary, units)) return null;
                if (units < 0 || units > previous.Length || (units == 0) != (previous.Length == 0)) return null;
                if (units > 0 && (range.MoveEndpointByUnit(Start, TextUnit.Character, -units) != -units ||
                    range.GetText(previous.Length + 1) != previous)) { Trace("span mismatch"); return null; }
            }
            return Active() ? new(tp, range, position) : null;
        }

        private static bool InBounds(TextPatternRange range, TextPatternRange boundary, int units) =>
            range.MoveEndpointByUnit(Start, TextUnit.Character, -units) == -units &&
            range.CompareEndpoints(Start, boundary, Start) >= 0;

        // Selection is a mutation. Always join it before returning, even on cancel.
        private async Task<bool> VerifyAsync(string next, CancellationToken token)
        {
            if (_anchor == null || await _anchor is not int origin || !Active()) return false;
            var previous = _streamed;
            try
            {
                SpanAtCaret? span = null;
                for (int i = 0; i < 3 && Active() && span == null; i++)
                {
                    if (i > 0) await Task.Delay(45, token);
                    span = await Task.Run(() => Locate(previous, origin), token)
                        .WaitAsync(TimeSpan.FromMilliseconds(850), token);
                }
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
                    // Electron can acknowledge Select several hundred ms later. Poll
                    // read-only metadata. Do not click, synthesize navigation, or
                    // delete a guessed number of characters when this times out.
                    long started = Environment.TickCount64;
                    do
                    {
                        if (!Active() || token.IsCancellationRequested) return false;
                        var selected = span.Pattern.GetSelection();
                        if (selected.Length != 1) return false;
                        if (selected[0].CompareEndpoints(Start, span.Range, Start) == 0 &&
                            selected[0].CompareEndpoints(End, span.Range, End) == 0)
                            return selected[0].GetText(previous.Length + 1) == previous && Active();
                        if (selected[0].CompareEndpoints(Start, selected[0], End) != 0 ||
                            selected[0].CompareEndpoints(Start, span.Range, End) != 0) return false;
                        await Task.Delay(25, token);
                    } while (Environment.TickCount64 - started < 1250);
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
                if (!await VerifyAsync(text, token)) { StreamStatus = "无法核对光标或选区"; _paused = true; return; }
                var delta = Delta(text);
                bool clipboard = paste || DictationField.PrefersPaste(_processName) || !TextDelivery.CanType(delta);
                var result = await SubmitAsync(delta, clipboard, !paste, token, Active, preview: true);
                if (result == DeliveryResult.Inserted) { _streamed = text; StreamStatus = "实时写入"; }
                else
                {
                    StreamStatus = Movement == "clipboard unavailable" ? "剪贴板不可用" : "输入框暂不可写";
                    _paused = result != DeliveryResult.ModifiersHeld && Movement != "clipboard unavailable";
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
