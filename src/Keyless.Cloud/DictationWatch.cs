using System.Windows.Automation;
using System.Windows.Automation.Text;
using Keyless.Core;

namespace Keyless.App.Native;

internal sealed partial class InputTarget
{
    // Independent of delivery. No new target acquisition, clipboard access, key
    // hooks or UIA document-wide text searches after the insertion.
    internal sealed record DictationWatch(nint Window, nint Focus, uint Process, uint ThreadId, int[] Id)
    {
        private static int _reading;
        private bool Active() => Window == GetForegroundWindow() &&
            GetWindowThreadProcessId(Window, out uint pid) == ThreadId && Process == pid && FocusOf(ThreadId) == Focus;

        private sealed record Slice(string Before, string After, bool Start, bool End);

        private Slice? Read(int reach, int ahead, CancellationToken token)
        {
            if (!Active() || token.IsCancellationRequested) return null;
            var field = AutomationElement.FocusedElement;
            bool Valid() => !token.IsCancellationRequested && Active() && field.Current.ProcessId == Process &&
                field.Current.HasKeyboardFocus && field.Current.IsEnabled &&
                field.GetCurrentPropertyValue(AutomationElement.IsPasswordProperty, true) is false &&
                Id.AsSpan().SequenceEqual(field.GetRuntimeId()) && Automation.Compare(field, AutomationElement.FocusedElement);
            if (field == null || !Valid()) return null;
            var type = field.Current.ControlType;
            if (type != ControlType.Edit && type != ControlType.Document && type != ControlType.ComboBox) return null;
            bool value = field.TryGetCurrentPattern(ValuePattern.Pattern, out var vp);
            if (value && ((ValuePattern)vp).Current.IsReadOnly || !value && type == ControlType.ComboBox) return null;
            if (!field.TryGetCurrentPattern(TextPattern.Pattern, out var pattern)) return null;
            var tp = (TextPattern)pattern;
            var selection = tp.GetSelection();
            const TextPatternRangeEndpoint start = TextPatternRangeEndpoint.Start, end = TextPatternRangeEndpoint.End;
            if (selection.Length != 1 || selection[0].GetAttributeValue(TextPattern.IsReadOnlyAttribute) is true) return null;
            var cursor = selection[0];
            if (cursor.CompareEndpoints(start, cursor, end) != 0) return new("", "", false, false);
            var left = cursor.Clone();
            var right = cursor.Clone();
            left.MoveEndpointByUnit(start, TextUnit.Character, -reach);
            right.MoveEndpointByUnit(end, TextUnit.Character, ahead);
            var doc = tp.DocumentRange;
            bool head = left.CompareEndpoints(start, doc, start) == 0;
            bool tail = right.CompareEndpoints(end, doc, end) == 0;
            if (!Valid()) return null;
            string before = left.GetText(reach + 1);
            string after = right.GetText(ahead + 1);
            if (before.Length > reach || after.Length > ahead || !Valid()) return null;
            if (tail) after = after.TrimEnd('\r', '\n');
            return new(before, after, head, tail);
        }

        internal sealed record FocusedSelectionInfo(
            string Selected,
            string? ProcessName,
            string? ObservedText,
            int? SelectionStart,
            System.Windows.Rect? ScreenBounds);

        /// <summary>
        /// Dedicated selection reader separate from caret-only watch loop (Section 19).
        /// Returns null when selection is empty (caret only), password-protected, or unsupported.
        /// Captures surrounding text, selection offset, and screen bounds for positional alignment and quick-remember menu.
        /// </summary>
        internal static FocusedSelectionInfo? TryReadFocusedSelection()
        {
            var hwnd = GetForegroundWindow();
            if (hwnd == 0) return null;
            string process = ApplicationName(hwnd);
            if (process.ToLowerInvariant() is "windowsterminal" or "wt" or "cmd" or "powershell" or "pwsh" or "conhost" or "mintty" or "mstsc")
                return null;
            try
            {
                var field = AutomationElement.FocusedElement;
                if (field == null || !field.Current.HasKeyboardFocus || !field.Current.IsEnabled ||
                    field.GetCurrentPropertyValue(AutomationElement.IsPasswordProperty, true) is not false)
                    return null;
                if (!field.TryGetCurrentPattern(TextPattern.Pattern, out var pattern)) return null;
                var sel = ((TextPattern)pattern).GetSelection();
                if (sel.Length != 1) return null;
                const TextPatternRangeEndpoint start = TextPatternRangeEndpoint.Start, end = TextPatternRangeEndpoint.End;
                // Empty range (caret only) means user selected nothing -> stop immediately!
                if (sel[0].CompareEndpoints(start, sel[0], end) == 0) return null;
                string rawSel = sel[0].GetText(80);
                string text = rawSel.Trim();
                if (text.Length is < 1 or > 64 || text.Contains('\n')) return null;

                string? observed = null;
                int? selStart = null;
                try
                {
                    var left = sel[0].Clone();
                    var right = sel[0].Clone();
                    left.MoveEndpointByUnit(end, TextUnit.Character, 0);
                    left.MoveEndpointByRange(end, sel[0], start);
                    left.MoveEndpointByUnit(start, TextUnit.Character, -64);
                    right.MoveEndpointByRange(start, sel[0], end);
                    right.MoveEndpointByUnit(end, TextUnit.Character, 64);
                    string before = left.GetText(65);
                    string after = right.GetText(65);
                    int leadTrim = rawSel.Length - rawSel.TrimStart().Length;
                    observed = before + rawSel + after;
                    selStart = before.Length + leadTrim;
                }
                catch { /* Fallback to selected word only */ }

                System.Windows.Rect? bounds = null;
                try
                {
                    var rects = sel[0].GetBoundingRectangles();
                    if (rects is { Length: > 0 } && !rects[0].IsEmpty)
                        bounds = rects[0];
                }
                catch { /* Optional anchor */ }

                return new FocusedSelectionInfo(text, process, observed, selStart, bounds);
            }
            catch { return null; }
        }

        internal async Task WatchAsync(string inserted, Action<string> accept, CancellationToken cancel)
        {
            if (!DictationChange.Eligible(inserted) || !Active()) return;
            using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(cancel);
            lifetime.CancelAfter(TimeSpan.FromSeconds(30));
            var token = lifetime.Token;
            WinEvent observer = (_, _, window, _, _, _, _) =>
            {
                if (window != Window || !Active()) lifetime.Cancel();
            };
            var hook = SetWinEventHook(3, 3, 0, observer, 0, 0, 0);
            if (hook == 0) return;
            try
            {
                DictationAnchor? anchor = null;
                string last = inserted;
                int stable = 0;
                for (int poll = 0; ; poll++)
                {
                    await Task.Delay(anchor == null ? 90 : 350, token);
                    if (!Active() || Interlocked.CompareExchange(ref _reading, 1, 0) != 0) return;
                    int reach = inserted.Length + (anchor == null ? 12 : 48);
                    var read = Task.Run(() =>
                    {
                        try { return Read(reach, anchor == null ? 12 : reach, token); }
                        finally { Volatile.Write(ref _reading, 0); }
                    });
                    var slice = await read.WaitAsync(TimeSpan.FromMilliseconds(1200), token);
                    if (slice == null || !Active() || token.IsCancellationRequested) return;
                    if (anchor == null)
                    {
                        anchor = DictationAnchor.Capture(slice.Before, slice.After, inserted, slice.Start, slice.End);
                        if (anchor != null) accept(inserted);
                        else if (poll >= 3) return;
                        continue;
                    }
                    if (slice is { Before: "", After: "", Start: false, End: false }) { stable = 0; continue; }
                    string sample = slice.Before + slice.After;
                    var current = anchor.Locate(sample, slice.Start, slice.End);
                    if (current == null) return;
                    int finish = anchor.Right.Length == 0 ? slice.Before.Length + slice.After.Length :
                        sample.IndexOf(anchor.Right, StringComparison.Ordinal);
                    if (slice.Before.Length < finish - current.Length || slice.Before.Length > finish) return;
                    stable = current == last ? stable + 1 : 0;
                    last = current;
                    if (current != inserted && stable >= 3)
                    {
                        accept(current);
                        return;
                    }
                }
            }
            finally
            {
                lifetime.Cancel();
                UnhookWinEvent(hook);
                GC.KeepAlive(observer);
            }
        }
    }
}
