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
            System.Windows.Rect? ScreenBounds,
            nint WindowHandle = 0);

        private static readonly HashSet<string> BlockedProcesses = new(StringComparer.OrdinalIgnoreCase)
        {
            "windowsterminal", "wt", "cmd", "powershell", "pwsh", "conhost", "openconsole",
            "mintty", "wezterm-gui", "alacritty", "mstsc", "vmware", "virtualbox", "putty", "xshell", "securecrt"
        };

        private static readonly HashSet<string> CursorPrefixWhitelist = new(StringComparer.OrdinalIgnoreCase)
        {
            "codex", "chatgpt", "code", "code - insiders", "cursor", "windsurf", "devenv",
            "winword", "wps", "notepad", "obsidian", "notion"
        };

        private static bool IsBlockedTarget(nint hwnd, string process)
        {
            if (BlockedProcesses.Contains(process)) return true;
            string title = WindowTitleOf(hwnd).ToLowerInvariant();
            if (title.Contains("terminal") || title.Contains("powershell") || title.Contains("cmd.exe") ||
                title.Contains("bash") || title.Contains("zsh") || title.Contains("web shell") ||
                title.Contains("ssh ") || title.Contains("remote desktop") || title.Contains("远程桌面"))
                return true;
            return false;
        }

        [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
        private static extern int GetWindowText(nint hWnd, System.Text.StringBuilder text, int maxCount);

        private static string WindowTitleOf(nint hwnd)
        {
            var sb = new System.Text.StringBuilder(256);
            int len = GetWindowText(hwnd, sb, sb.Capacity);
            return len > 0 ? sb.ToString(0, len) : "";
        }

        /// <summary>
        /// Optional L2 read-only cursor prefix reader (default OFF): reads up to 120 chars before caret
        /// strictly inside whitelisted coding/doc apps, never password fields, never persisted to disk.
        /// </summary>
        internal static string? TryReadCursorPrefix(nint hwnd, int maxChars = 120)
        {
            if (hwnd == 0 || IsOwnWindow(hwnd) || GetForegroundWindow() != hwnd) return null;
            string process = ApplicationName(hwnd);
            if (!CursorPrefixWhitelist.Contains(process) || IsBlockedTarget(hwnd, process)) return null;
            try
            {
                var field = AutomationElement.FocusedElement;
                if (field == null || !field.Current.HasKeyboardFocus || !field.Current.IsEnabled ||
                    field.GetCurrentPropertyValue(AutomationElement.IsPasswordProperty, true) is not false)
                    return null;
                if (GetForegroundWindow() != hwnd) return null;
                if (!field.TryGetCurrentPattern(TextPattern.Pattern, out var pattern)) return null;
                var sel = ((TextPattern)pattern).GetSelection();
                if (sel.Length != 1) return null;
                const TextPatternRangeEndpoint start = TextPatternRangeEndpoint.Start, end = TextPatternRangeEndpoint.End;
                var left = sel[0].Clone();
                left.MoveEndpointByRange(end, sel[0], start);
                left.MoveEndpointByUnit(start, TextUnit.Character, -maxChars);
                string text = left.GetText(maxChars + 1).Trim();
                if (GetForegroundWindow() != hwnd) return null;
                if (text.Length == 0 || PersonalAI.Sensitive(text)) return null;
                return text.Length > maxChars ? text[^maxChars..] : text;
            }
            catch { return null; }
        }

        /// <summary>
        /// Dedicated selection reader separate from caret-only watch loop (Section 19).
        /// Priority 1: UIA TextPattern.GetSelection() (zero clipboard touch).
        /// Priority 2 (ONLY when allowClipboardFallback == true on explicit hotkey / Alt+RightClick):
        ///   Sequence-number-verified Ctrl+C capture + verified restore in non-terminal, non-password apps (e.g. WeChat/Feishu).
        /// </summary>
        internal static FocusedSelectionInfo? TryReadFocusedSelection(bool allowClipboardFallback = false)
        {
            var hwnd = GetForegroundWindow();
            if (hwnd == 0 || IsOwnWindow(hwnd)) return null;
            string process = ApplicationName(hwnd);
            if (IsBlockedTarget(hwnd, process)) return null;

            bool isPassword = false;
            try
            {
                var field = AutomationElement.FocusedElement;
                if (field != null)
                {
                    if (field.GetCurrentPropertyValue(AutomationElement.IsPasswordProperty, true) is not false)
                    {
                        isPassword = true;
                        return null;
                    }
                    if (field.Current.HasKeyboardFocus && field.Current.IsEnabled &&
                        field.TryGetCurrentPattern(TextPattern.Pattern, out var pattern))
                    {
                        var sel = ((TextPattern)pattern).GetSelection();
                        if (sel.Length == 1)
                        {
                            const TextPatternRangeEndpoint start = TextPatternRangeEndpoint.Start, end = TextPatternRangeEndpoint.End;
                            // Empty range (caret only) means user selected nothing -> stop immediately (do NOT fallback to Ctrl+C)!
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

                            return new FocusedSelectionInfo(text, process, observed, selStart, bounds, hwnd);
                        }
                    }
                }
            }
            catch { /* Fall through to safe clipboard fallback if explicitly allowed */ }

            if (!allowClipboardFallback || isPassword) return null;

            // Priority 2: Explicit hotkey / Alt+RightClick safe Ctrl+C fallback for WeChat/Feishu/custom editors
            string? copied = PasteText.CaptureSelectedTextViaCtrlC(SendCleanCtrlC, () => GetForegroundWindow() == hwnd);
            if (string.IsNullOrWhiteSpace(copied)) return null;
            string clean = copied.Trim();
            if (clean.Length is < 1 or > 64 || clean.Contains('\n') || PersonalAI.Sensitive(clean)) return null;
            return new FocusedSelectionInfo(clean, process, null, null, null, hwnd);
        }

        private static void SendCleanCtrlC()
        {
            // Release Alt/Shift cleanly first (e.g. if triggered by Alt+RightClick or Ctrl+Alt+Shift+R) so Ctrl+C fires cleanly.
            Input[] seq =
            [
                new() { Type = 1, Key = 0x12, Flags = 2 }, // Alt up
                new() { Type = 1, Key = 0xA4, Flags = 2 }, // LAlt up
                new() { Type = 1, Key = 0xA5, Flags = 2 }, // RAlt up
                new() { Type = 1, Key = 0x10, Flags = 2 }, // Shift up
                new() { Type = 1, Key = 0x11, Flags = 0 }, // Ctrl down
                new() { Type = 1, Key = 0x43, Flags = 0 }, // C down
                new() { Type = 1, Key = 0x43, Flags = 2 }, // C up
                new() { Type = 1, Key = 0x11, Flags = 2 }  // Ctrl up
            ];
            SendInput((uint)seq.Length, seq, System.Runtime.InteropServices.Marshal.SizeOf<Input>());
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
