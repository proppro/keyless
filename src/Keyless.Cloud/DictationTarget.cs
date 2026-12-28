using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Automation;
using Keyless.Core;

namespace Keyless.App.Native;

internal sealed partial class InputTarget
{
    // The legacy app also reads selected text. Its stricter checks remain separate.
    // Acquisition uses non-content metadata. Live updates verify their own span separately.
    internal sealed partial class DictationTarget : IDisposable
    {
        private readonly nint _window, _focus, _foregroundHook, _focusHook;
        private readonly uint _process, _thread;
        private readonly WinEvent _observer;
        private readonly FocusNotifications _notifications;
        private readonly Task<DictationField> _initial;
        private readonly uint? _inputTick;
        private DictationField _field;
        private volatile bool _armed, _moved;
        private int _pendingChecks;
        internal string Movement { get; private set; } = "";
        private bool _attempted;
        internal nint WindowHandle => _window;
        internal string WindowTitle => ReadWindowTitle(_window);
        internal bool LeftWindow { get; private set; }
        internal bool Moved => _moved || LeftWindow;
        private volatile bool _password;
        internal bool Protected => _password || _field.Kind == FieldKind.Password;
        internal DictationWatch? Watch => !Moved && !Protected &&
            _field is { Kind: FieldKind.Editable, Id.Length: > 0 } ? new(_window, _focus, _process, _thread, _field.Id) : null;
        internal bool Opaque => _field.Kind == FieldKind.Opaque;

        private readonly Action<string>? _trace;
        internal void Trace(string message) => _trace?.Invoke(message);

        public DictationTarget(nint window, Action<string>? trace = null)
        {
            _trace = trace;
            _inputTick = RightControl.LastInputTick();
            _window = window;
            _thread = GetWindowThreadProcessId(window, out _process);
            _focus = FocusOf(_thread);
            _observer = (_, kind, hwnd, _, _, _, _) =>
            {
                if (kind == 3 && hwnd != _window) LeftWindow = true;
                // EVENT_OBJECT_FOCUS includes notifications for the SAME editor, IME and child windows.
                // Check the real foreground target instead of trusting notification sender IDs.
                ObserveFocus();
                if (kind == 0x8005) OnFieldChanged();
            };
            _foregroundHook = SetWinEventHook(3, 3, 0, _observer, 0, 0, 0);
            if (_process != 0) _focusHook = SetWinEventHook(0x8005, 0x8005, 0, _observer, _process, 0, 0);
            if (_shared == null || _shared.Ready.IsCompletedSuccessfully && !_shared.Ready.Result)
                _shared = new FocusNotifications();
            _notifications = _shared;
            _notifications.Changed += OnFieldChanged;
            _initial = ReadAsync();
        }

        public void Dispose()
        {
            _armed = false;
            _notifications.Changed -= OnFieldChanged;
            if (_foregroundHook != 0) UnhookWinEvent(_foregroundHook);
            if (_focusHook != 0) UnhookWinEvent(_focusHook);
            GC.KeepAlive(_observer);
        }

        // Focus notifications can refer to a container or a newly created accessibility
        // proxy for the same control. Only compare two independently queried *focused* fields.
        private void OnFieldChanged()
        {
            if (!_armed || LeftWindow || _password || Interlocked.Increment(ref _pendingChecks) != 1) return;
            _ = CheckEditorAsync();
        }

        private async Task CheckEditorAsync()
        {
            // Coalesce bursts but do not lose the last notification during a provider read.
            // Keep detecting password fields even after automatic delivery has been revoked.
            while (_armed && !LeftWindow && !_password)
            {
                int batch = Volatile.Read(ref _pendingChecks);
                var next = await ReadBoundAsync().ConfigureAwait(false);
                Trace($"notification={next.Kind}, changed={_field.DifferentId(next.Id)}");
                if (next.Kind == FieldKind.Password) _password = true;
                if (_armed && (_field.DifferentId(next.Id) || _password))
                {
                    Movement = "editor";
                    _moved = true;
                }
                if (Interlocked.Add(ref _pendingChecks, -batch) == 0) return;
            }
        }

        // Re-rendering may temporarily expose the host again. Never change the
        // original identity. Only retry metadata reads, never an input batch.
        private async Task<DictationField> ReadBoundAsync(CancellationToken token = default)
        {
            var current = await ReadAsync().WaitAsync(token).ConfigureAwait(false);
            if (!current.Pending || _field.Kind != FieldKind.Editable || _field.Id == null) return current;
            using var budget = CancellationTokenSource.CreateLinkedTokenSource(token);
            budget.CancelAfter(150);
            try
            {
                for (int i = 0; i < 3 && current.Pending; i++)
                {
                    await Task.Delay(20, budget.Token).ConfigureAwait(false);
                    current = await ReadAsync().WaitAsync(budget.Token).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) when (!token.IsCancellationRequested) { }
            return current;
        }

        internal void ObserveFocus()
        {
            if (_window == 0 || _window != GetForegroundWindow() || _thread == 0 ||
                GetWindowThreadProcessId(_window, out uint pid) != _thread || _process != pid)
                LeftWindow = true;
            else
            {
                var focused = FocusOf(_thread);
                if (_focus == 0 || focused != 0 && focused != _focus)
                {
                    Movement = "HWND";
                    _moved = true;
                }
            }
        }

        // The microphone buffers locally during acquisition. Never replace a
        // known editor with another one, including two fields sharing an HWND.
        private async Task<DictationField> ResolveContainerAsync(DictationField initial, CancellationToken token)
        {
            var acquisition = new InitialField();
            using var budget = CancellationTokenSource.CreateLinkedTokenSource(token);
            budget.CancelAfter(300);
            try
            {
                for (int i = 0; i < 6; i++)
                {
                    await Task.Delay(i < 2 ? 20 : 35, budget.Token);
                    ObserveFocus();
                    if (Moved) break;
                    var sample = await ReadAsync().WaitAsync(budget.Token);
                    ObserveFocus();
                    Trace($"resolve={sample.Kind}, focus={sample.Focus}");
                    if (sample.Kind == FieldKind.Password) return sample;
                    // Do NOT abort just because LastInputTick advanced (short-tap key release or tiny mouse drift).
                    // Only abort when focus HWND or editor identity actually moved away.
                    if (Moved || FocusOf(_thread) != _focus || (sample.Pending && initial.DifferentId(sample.Id)))
                    {
                        Movement = "focus during acquisition";
                        _moved = true;
                        return initial;
                    }
                    acquisition.Observe(sample);
                    if (acquisition.Changed)
                    {
                        Movement = "editor during acquisition";
                        _moved = true;
                        return initial;
                    }
                    if (acquisition.Resolved is { } resolved) return resolved;
                }
            }
            catch (OperationCanceledException) when (!token.IsCancellationRequested) { return default; }
            return initial;
        }

        internal async Task<bool> CanStartOnlineAsync(CancellationToken token = default)
        {
            _field = await _initial.WaitAsync(token);
            Trace($"initial={_field.Kind}, id={_field.Id?.Length}, hwnd={_focus != 0}");
            if (_field.Pending)
                _field = await ResolveContainerAsync(_field, token);
            ObserveFocus();
            _armed = !LeftWindow && _field.AllowsSpeech;
            return _armed;
        }

        private static string ReadWindowTitle(nint hwnd)
        {
            if (hwnd == 0) return "";
            var sb = new StringBuilder(256);
            int len = GetWindowText(hwnd, sb, sb.Capacity);
            return len > 0 ? sb.ToString(0, len) : "";
        }

        // Explicit, opt-in command only. Never copy the selection through the clipboard.
        internal async Task<string?> CommandSelectionAsync(CancellationToken token)
        {
            ObserveFocus();
            if (Moved || _field is not { Kind: FieldKind.Editable, Id: not null }) return null;
            try
            {
                string? selection = await Task.Run(() =>
                {
                    var element = FocusedControl(_focus);
                    if (element == null || element.Current.IsPassword || !element.Current.HasKeyboardFocus ||
                        !_field.Id.SequenceEqual(element.GetRuntimeId()) ||
                        !element.TryGetCurrentPattern(TextPattern.Pattern, out var pattern)) return null;
                    var ranges = ((TextPattern)pattern).GetSelection();
                    if (ranges.Length != 1 || element.Current.IsPassword) return null;
                    var text = ranges[0].GetText(12001);
                    return text.Length <= 12000 ? text : null;
                }, token).WaitAsync(TimeSpan.FromMilliseconds(900), token);
                ObserveFocus();
                return Moved ? null : selection;
            }
            catch (Exception) when (!token.IsCancellationRequested) { return null; }
        }

        internal static bool IsWindowAlive(nint hwnd) => hwnd != 0 && IsWindow(hwnd);

        /// <summary>
        /// Safe in-place replacement for Command Mode (右 Ctrl + 空格):
        /// Re-verifies same window, same control RuntimeId, and identical selection text before pasting.
        /// If anything changed, aborts cleanly so caller keeps the rewrite in Keyless preview.
        /// </summary>
        internal async Task<DeliveryResult> TryReplaceCommandSelectionAsync(
            string expectedSelection,
            string replacement,
            CancellationToken token,
            Func<bool> canStillInsert)
        {
            if (!_armed || _attempted || !TextDelivery.CanPaste(replacement)) return DeliveryResult.ManualOnly;
            _attempted = true;
            if (_foregroundHook == 0 || _focusHook == 0) return DeliveryResult.CannotVerify;
            ObserveFocus();
            if (Moved || _focus == 0 || FocusOf(_thread) != _focus) return DeliveryResult.FocusChanged;
            for (int i = 0; i < 40 && ModifiersHeld(); i++) await Task.Delay(20, token);
            if (ModifiersHeld()) return DeliveryResult.ModifiersHeld;
            await Task.Delay(35, token);
            if (ModifiersHeld()) return DeliveryResult.ModifiersHeld;

            var currentSelection = await CommandSelectionAsync(token);
            if (Moved || !string.Equals(currentSelection, expectedSelection, StringComparison.Ordinal))
                return DeliveryResult.FocusChanged;

            var process = ApplicationName(_window);
            if (IsTerminal(process)) return DeliveryResult.ManualOnly;
            if (Protected) return DeliveryResult.CannotVerify;
            if (!canStillInsert()) return DeliveryResult.ManualOnly;

            return await SubmitAsync(replacement, useClipboard: true, allowTyping: false, token, canStillInsert);
        }

        private async Task<DictationField> ReadAsync()
        {
            if (_window == 0 || _thread == 0 || _process == 0) return default;
            try
            {
                // Bound unresponsive out-of-process providers. Allow one fresh read of a stale element.
                return await Task.Run(() =>
                {
                    try { return Read(); }
                    catch (ElementNotAvailableException) { return Read(); }
                }).WaitAsync(TimeSpan.FromMilliseconds(1200));
            }
            catch (Exception e) { Trace($"read={e.GetType().Name} 0x{e.HResult:X}"); return default; }
        }

        private DictationField Read()
        {
            var name = new StringBuilder(128);
            GetClassName(_focus, name, name.Capacity);
            string cls = name.ToString();
            bool edit = cls.Equals("Edit", StringComparison.OrdinalIgnoreCase) ||
                cls.StartsWith("RichEdit", StringComparison.OrdinalIgnoreCase);
            long style = edit ? GetWindowLongPtr(_focus, -16).ToInt64() : 0;
            if ((style & 0x20) != 0) return new(FieldKind.Password, null); // ES_PASSWORD
            var field = FocusedControl(_focus);
            if (field?.Current.IsPassword == true) return new(FieldKind.Password, null);
            int[]? id = null;
            try { id = field?.GetRuntimeId() is { Length: > 0 } runtime ? runtime : null; }
            catch (NotSupportedException) { }
            if ((style & 0x800) != 0 || field?.Current.IsEnabled == false) return new(FieldKind.ReadOnly, id);

            // An edit hosted by a renderer need not have the top-level window's process ID.
            // Use the focused HWND's process or a real HWND ancestor for cross-process providers.
            if (field != null && !BelongsToWindow(field)) return new(FieldKind.Opaque, id);
            if (edit) return new(FieldKind.Editable, id);
            var gui = new GuiThreadInfo { Size = (uint)Marshal.SizeOf<GuiThreadInfo>() };
            bool caret = GetGUIThreadInfo(_thread, ref gui) && gui.Focus == _focus &&
                gui.Caret != 0 && (gui.Caret == _focus || IsChild(_focus, gui.Caret)) && gui.Bottom > gui.Top;
            if (field == null) return new(caret ? FieldKind.Editable : FieldKind.Opaque, null);
            var type = field.Current.ControlType;
            if (type == ControlType.MenuBar || type == ControlType.TitleBar ||
                type == ControlType.Button || type == ControlType.MenuItem || type == ControlType.CheckBox ||
                type == ControlType.Hyperlink || type == ControlType.RadioButton || type == ControlType.Slider)
                return new(FieldKind.ReadOnly, id);

            bool text = type == ControlType.Edit || type == ControlType.ComboBox ||
                type == ControlType.Document || type == ControlType.Custom ||
                type == ControlType.Pane || type == ControlType.Group || type == ControlType.Text;
            bool focused = field.Current.HasKeyboardFocus;
            Trace($"uia={type.ProgrammaticName}, focused={focused}");
            DictationField result;
            try { result = Classify(field, type, id, text, caret); }
            catch (Exception ex) when (ex is InvalidOperationException or NotSupportedException or COMException or ArgumentException)
            {
                // Custom controls can advertise patterns that throw on use. Do not discard
                // the whole recording after checking password metadata successfully.
                result = new(FieldKind.Opaque, id);
            }
            if (focused) return result with { Focus = FieldFocus.Focused };
            // A native caret or editable pattern is already positive evidence.
            // A custom control need not implement UIA HasKeyboardFocus.
            if (result.Kind == FieldKind.Opaque &&
                (type == ControlType.Pane || type == ControlType.Group || type == ControlType.Document ||
                 type == ControlType.Custom || type == ControlType.Window))
                return new(FieldKind.Opaque, id, FieldFocus.UnfocusedContainer);
            return result;
        }

        private static DictationField Classify(AutomationElement field, ControlType type, int[]? id, bool text, bool caret)
        {
            if (text && field.TryGetCurrentPattern(ValuePattern.Pattern, out var value))
                return new(((ValuePattern)value).Current.IsReadOnly ? FieldKind.ReadOnly : FieldKind.Editable, id);
            if (text && field.TryGetCurrentPattern(TextPattern.Pattern, out var pattern))
            {
                // Only ask for read-only metadata, never read the text or user's selection.
                var selection = ((TextPattern)pattern).GetSelection();
                if (selection.Length == 1 && selection[0].GetAttributeValue(TextPattern.IsReadOnlyAttribute) is bool locked)
                    return new(locked ? FieldKind.ReadOnly : FieldKind.Editable, id);
            }
            // UIA_AriaRolePropertyId is not exported by every managed UIA version.
            var role = AutomationProperty.LookupById(30101) is { } aria
                ? field.GetCurrentPropertyValue(aria, true) as string : null;
            bool editor = type == ControlType.Edit || role is "textbox" or "searchbox";
            return new(caret || editor && field.Current.HasKeyboardFocus ? FieldKind.Editable : FieldKind.Opaque, id);
        }

        private bool BelongsToWindow(AutomationElement field)
        {
            GetWindowThreadProcessId(_focus, out uint focusProcess);
            var process = field.Current.ProcessId;
            if (process == _process || process == focusProcess) return true;
            for (int i = 0; field != null && i < 12; i++, field = TreeWalker.RawViewWalker.GetParent(field))
            {
                nint handle = field.Current.NativeWindowHandle;
                if (handle != 0) return handle == _window || IsChild(_window, handle);
            }
            return false;
        }

        internal async Task<DeliveryResult> TryInsertAsync(string text, bool paste, CancellationToken token,
            Func<bool> canStillInsert)
        {
            if (!_armed || _attempted || !TextDelivery.CanPaste(text)) return DeliveryResult.ManualOnly;
            _attempted = true;
            if (_foregroundHook == 0 || _focusHook == 0) return DeliveryResult.CannotVerify;
            ObserveFocus();
            if (Moved || _focus == 0 || FocusOf(_thread) != _focus) return DeliveryResult.FocusChanged;
            for (int i = 0; i < 40 && ModifiersHeld(); i++) await Task.Delay(20, token);
            if (ModifiersHeld()) return DeliveryResult.ModifiersHeld;
            // Give the target window's message queue a brief settle tick so WM_KEYUP
            // (e.g. Right Ctrl release) is processed before VK_PACKET / Ctrl+V arrives.
            await Task.Delay(35, token);
            if (ModifiersHeld()) return DeliveryResult.ModifiersHeld;
            var current = await ReadBoundAsync(token);
            Trace($"final={current.Kind}, id={current.Id?.Length}, changed={_field.DifferentId(current.Id)}");
            token.ThrowIfCancellationRequested();
            ObserveFocus();
            if (Moved || _field.DifferentId(current.Id))
            {
                if (!Moved) Movement = "final editor";
                return DeliveryResult.FocusChanged;
            }
            var process = ApplicationName(_window);
            // A terminal could execute pasted line breaks as commands.
            if (IsTerminal(process))
                return DeliveryResult.ManualOnly;
            if (Protected || current.Kind == FieldKind.Password || current.Kind == FieldKind.ReadOnly)
                return DeliveryResult.CannotVerify;
            bool automatic = !paste && _field.SupportsAutoPaste(current, process) &&
                (!TextDelivery.CanType(text) || DictationField.PrefersPaste(process));
            if (!_field.CanDeliver(current, paste || automatic)) return DeliveryResult.CannotVerify;
            if (!canStillInsert()) return DeliveryResult.ManualOnly;
            if (ModifiersHeld()) return DeliveryResult.ModifiersHeld;
            if (_anchor != null && await _anchor != null)
            {
                if (!await VerifyAsync(text, token))
                    return _streamed.Length == 0 ? DeliveryResult.FocusChanged : DeliveryResult.Incomplete;
                if (text == _streamed) return DeliveryResult.Inserted;
                text = Delta(text);
                automatic |= !TextDelivery.CanType(text);
            }
            return await SubmitAsync(text, paste || automatic, !paste && _field.CanDeliver(current, false),
                token, canStillInsert);
        }

        private async Task<DeliveryResult> SubmitAsync(string text, bool useClipboard, bool allowTyping,
            CancellationToken token, Func<bool> canStillInsert, bool preview = false)
        {
            token.ThrowIfCancellationRequested();
            bool held = preview && RightCtrlOnly();
            if (held) useClipboard = true; // VK_PACKET may be ignored while Ctrl is down.
            using var clipboard = useClipboard ? new PasteText() : null;
            if (clipboard != null && !clipboard.Put(text))
            {
                // Never flatten completed paragraphs if the user's rich clipboard cannot be restored.
                if (held || !allowTyping || !TextDelivery.CanType(text))
                {
                    Movement = "clipboard unavailable";
                    return DeliveryResult.ManualOnly;
                }
                useClipboard = false;
            }
            if (!useClipboard && !TextDelivery.CanType(text)) return DeliveryResult.ManualOnly;
            // Never synthesize a release for a physically held modifier.
            var events = held ? PasteEvents()[1..3] : useClipboard ? PasteEvents() : UnicodeEvents(text);
            token.ThrowIfCancellationRequested();
            ObserveFocus();
            if (Moved || _focus == 0 || FocusOf(_thread) != _focus) return DeliveryResult.FocusChanged;
            if (held ? !RightCtrlOnly() : ModifiersHeld()) return DeliveryResult.ModifiersHeld;
            if (!canStillInsert() || Protected || useClipboard && !clipboard!.Current)
            {
                Movement = "deadline or clipboard changed";
                return DeliveryResult.ManualOnly;
            }
            uint sent = SendInput((uint)events.Length, events, Marshal.SizeOf<Input>());
            if (useClipboard && sent > 0 && sent < events.Length)
            {
                // Release only keys we pressed if the system accepted a partial shortcut. Never retry the text.
                var up = held ? events[1..] : sent == 2 ? events[2..] : events[3..];
                SendInput((uint)up.Length, up, Marshal.SizeOf<Input>());
            }
            Trace($"sent={sent}/{events.Length}");
            if (useClipboard && sent > 0) await clipboard!.FinishAsync();
            return TextDelivery.Submission(sent, events.Length);
        }

        private static Input[] PasteEvents() =>
        [
            new() { Type = 1, Key = 0xA2 }, new() { Type = 1, Key = 0x56 },
            new() { Type = 1, Key = 0x56, Flags = 2 }, new() { Type = 1, Key = 0xA2, Flags = 2 }
        ];

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetClassName(nint hwnd, StringBuilder name, int maxLength);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetWindowText(nint hwnd, StringBuilder text, int maxLength);
        [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
        private static extern nint GetWindowLongPtr(nint hwnd, int index);
        [DllImport("user32.dll")]
        private static extern bool IsChild(nint parent, nint child);
        [DllImport("user32.dll")]
        private static extern bool IsWindow(nint hwnd);
    }
}
