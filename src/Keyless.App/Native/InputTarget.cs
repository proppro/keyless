using System.Runtime.InteropServices;
using System.Windows.Automation;
using Keyless.Core;

namespace Keyless.App.Native;

/// <summary>Delivery checks identity and editability only. Reading an explicit selection is a separate action.</summary>
internal sealed partial class InputTarget : IDisposable
{
    private readonly nint _window;
    private readonly nint _focus;
    private readonly uint _process;
    private readonly Task<int[]?> _identity;
    private FocusNotifications? _notifications;
    private volatile bool _lost;
    internal bool LostFocus => _lost;
    private bool _attempted;
    public CorrectionSource? Source { get; private set; }

    // No target hook, COM reference or text is kept after delivery. The user must select
    // the corrected sentence in the very same control and invoke the learning shortcut.
    internal sealed class CorrectionSource(nint window, nint focus, uint process, int[] identity)
    {
        private readonly long _expires = Environment.TickCount64 + 120_000;

        private bool IsCurrent()
        {
            uint thread = GetWindowThreadProcessId(window, out var pid);
            return Environment.TickCount64 <= _expires && window == GetForegroundWindow() &&
                process == pid && focus == FocusOf(thread);
        }

        public async Task<string?> ReadSelectionAsync()
        {
            if (!IsCurrent()) return null;
            try
            {
                var result = await Task.Run(() =>
                {
                    var element = FocusedControl(focus);
                    if (!IsCurrent() || !IsEditable(element, process) ||
                        !identity.SequenceEqual(element.GetRuntimeId()) ||
                        !element.TryGetCurrentPattern(TextPattern.Pattern, out var pattern)) return null;
                    var selection = ((TextPattern)pattern).GetSelection();
                    if (selection.Length != 1 || !IsCurrent() || element.Current.IsPassword) return null;
                    string text = selection[0].GetText(257);
                    return text.Length <= 256 && TextDelivery.CanType(text) ? text : null;
                }).WaitAsync(TimeSpan.FromMilliseconds(750));
                return IsCurrent() ? result : null;
            }
            catch (Exception) { return null; } // Third-party UI Automation provider disappeared or timed out.
        }
    }
    private readonly WinEvent _observer;
    private readonly nint _foregroundHook, _focusHook;

    // Out-of-context events arrive on the installing dispatcher thread, including
    // changes between virtual controls that share a browser's native HWND.
    private delegate void WinEvent(nint hook, uint kind, nint hwnd, int obj, int child, uint thread, uint time);
    [DllImport("user32.dll")]
    private static extern nint SetWinEventHook(uint min, uint max, nint module, WinEvent callback,
        uint process, uint thread, uint flags);
    [DllImport("user32.dll")]
    private static extern bool UnhookWinEvent(nint hook);

    public void Dispose()
    {
        if (_notifications != null) _notifications.Changed -= LoseFocus;
        if (_foregroundHook != 0) UnhookWinEvent(_foregroundHook);
        if (_focusHook != 0) UnhookWinEvent(_focusHook);
        GC.KeepAlive(_observer);
    }

    public static string ApplicationName(nint window)
    {
        GetWindowThreadProcessId(window, out var pid);
        if (pid == 0) return "";
        try
        {
            using var process = System.Diagnostics.Process.GetProcessById((int)pid);
            return process.ProcessName;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return "";
        }
    }

    private InputTarget(nint window, nint focus, uint process)
    {
        _window = window;
        _focus = focus;
        _process = process;
        const uint foreground = 3, focusChanged = 0x8005;
        _observer = (_, kind, hwnd, _, _, _, _) =>
        {
            if (kind == focusChanged || hwnd != _window) _lost = true;
        };
        _foregroundHook = SetWinEventHook(foreground, foreground, 0, _observer, 0, 0, 0);
        if (process != 0) _focusHook = SetWinEventHook(focusChanged, focusChanged, 0, _observer, process, 0, 0);
        _identity = _focusHook == 0 || _foregroundHook == 0 ? Task.FromResult<int[]?>(null) : WatchFocusAsync();
    }

    public static bool IsOwnWindow() => IsOwnWindow(GetForegroundWindow());

    public static bool IsOwnWindow(nint window)
    {
        GetWindowThreadProcessId(window, out var process);
        return process == Environment.ProcessId;
    }

    public static InputTarget Capture() => Capture(GetForegroundWindow());

    public static InputTarget Capture(nint window)
    {
        var thread = GetWindowThreadProcessId(window, out var process);
        return new(window, FocusOf(thread), process);
    }

    // A switch away and back must not silently restore the original delivery permission.
    public void ObserveFocus()
    {
        if (_lost) return;
        var thread = GetWindowThreadProcessId(_window, out var process);
        if (_window == 0 || _window != GetForegroundWindow() || _process != process
            || _focus == 0 || _focus != FocusOf(thread)) _lost = true;
    }

    internal async Task<bool> CanStartOnlineAsync()
    {
        var identity = await _identity;
        ObserveFocus();
        return !_lost && identity != null;
    }

    internal async Task<bool> StillEditableAsync()
    {
        var original = await _identity;
        ObserveFocus();
        if (_lost || original == null) return false;
        var current = await IdentifyAsync();
        ObserveFocus();
        return !_lost && current != null && current.SequenceEqual(original);
    }

    public async Task<DeliveryResult> TryInsertAsync(string text, CancellationToken cancellation, Func<bool>? triggerDown = null,
        Func<bool>? canStillInsert = null)
    {
        if (_attempted) return DeliveryResult.ManualOnly;
        _attempted = true;
        bool KeysHeld() => ModifiersHeld() || triggerDown?.Invoke() == true;
        if (!TextDelivery.CanType(text)) return DeliveryResult.ManualOnly;
        ObserveFocus();
        if (_lost) return DeliveryResult.FocusChanged;
        var before = await _identity;
        if (before is null) return DeliveryResult.CannotVerify;

        // The shortcut can still be held down when a short phrase is already decoded.
        for (int i = 0; i < 40 && KeysHeld(); i++) await Task.Delay(20, cancellation);
        if (KeysHeld()) return DeliveryResult.ModifiersHeld;
        var now = await IdentifyAsync();
        if (now is null || !before.SequenceEqual(now)) return DeliveryResult.FocusChanged;
        var events = UnicodeEvents(text);
        cancellation.ThrowIfCancellationRequested();
        ObserveFocus();
        if (_lost) return DeliveryResult.FocusChanged;
        if (KeysHeld()) return DeliveryResult.ModifiersHeld;
        if (canStillInsert?.Invoke() == false) return DeliveryResult.ManualOnly;
        uint sent = SendInput((uint)events.Length, events, Marshal.SizeOf<Input>());
        if (sent == events.Length && text.Length <= 256) Source = new(_window, _focus, _process, now);
        return TextDelivery.Submission(sent, events.Length);
    }

    private static Input[] UnicodeEvents(string text)
    {
        var events = new Input[text.Length * 2];
        for (int i = 0; i < text.Length; ++i)
        {
            events[i * 2] = new Input { Type = 1, Scan = text[i], Flags = 4 };
            events[i * 2 + 1] = new Input { Type = 1, Scan = text[i], Flags = 4 | 2 };
        }
        return events;
    }

    private static bool IsEditable(AutomationElement element, uint process)
    {
        if (element is null || element.Current.ProcessId != process
            || element.GetCurrentPropertyValue(AutomationElement.IsPasswordProperty, true) is not false
            || !element.Current.HasKeyboardFocus || !element.Current.IsEnabled) return false;
        var type = element.Current.ControlType;
        if (type != ControlType.Edit && type != ControlType.Document && type != ControlType.ComboBox)
            return false;
        if (element.TryGetCurrentPattern(ValuePattern.Pattern, out var value))
        {
            if (((ValuePattern)value).Current.IsReadOnly) return false;
        }
        else if (element.TryGetCurrentPattern(TextPattern.Pattern, out var pattern))
        {
            var ranges = ((TextPattern)pattern).GetSelection();
            if (ranges.Length != 1 || ranges[0].GetAttributeValue(TextPattern.IsReadOnlyAttribute) is not false)
                return false;
        }
        else return false;
        return true;
    }

    // Some desktop providers fail the global focus query (E_FAIL) even when the
    // focused HWND exposes the editor. Search only that HWND for an actual focus
    // claim and leave all password, identity and read-only checks to the caller.
    private static AutomationElement FocusedControl(nint handle)
    {
        try { return AutomationElement.FocusedElement; }
        catch (COMException ex) when (ex.HResult == unchecked((int)0x80004005) && handle != 0)
        {
            var root = AutomationElement.FromHandle(handle);
            // A Win32 title/menu proxy may also report focus. It cannot be the editor.
            var matches = root.FindAll(TreeScope.Subtree,
                new PropertyCondition(AutomationElement.HasKeyboardFocusProperty, true));
            AutomationElement? focused = null;
            foreach (AutomationElement match in matches)
            {
                var type = match.Current.ControlType;
                if (type == ControlType.MenuBar || type == ControlType.TitleBar || type == ControlType.Window) continue;
                if (focused != null) throw; // Ambiguous provider. Never pick one of several fields.
                focused = match;
            }
            if (focused != null) return focused;
            throw;
        }
    }

    private int[]? Identify()
    {
        var element = FocusedControl(_focus);
        if (!IsEditable(element, _process)) return null;
        return element.GetRuntimeId() is { Length: > 0 } id ? id : null;
    }

    // WPF controls may share an HWND. A rapid switch away and back must still revoke delivery.
    // UI Automation serializes subscription changes system-wide. Repeated registration/removal
    // can stall for seconds. Share one lazy, data-free signal until disconnect or shutdown.
    // Only active targets subscribe. Never access the event sender or its text.
    private sealed class FocusNotifications
    {
        public event Action? Changed;
        private readonly TaskCompletionSource<bool> _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _stop = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task<bool> Ready => _ready.Task;

        public FocusNotifications() =>
            _ = Task.Factory.StartNew(Run, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);

        private void Run()
        {
            AutomationFocusChangedEventHandler changed = (_, _) => Changed?.Invoke();
            try
            {
                Automation.AddAutomationFocusChangedEventHandler(changed);
                try
                {
                    _ready.TrySetResult(true);
                    _stop.Task.GetAwaiter().GetResult();
                }
                finally { Automation.RemoveAutomationFocusChangedEventHandler(changed); }
            }
            catch (Exception) { _ready.TrySetResult(false); }
        }

        public void Stop() => _stop.TrySetResult();
    }

    // Creation, target teardown and disconnect are serialized by the UI dispatcher.
    private static FocusNotifications? _shared;
    public static void StopFocusNotifications()
    {
        _shared?.Stop();
        _shared = null;
    }

    private void LoseFocus() => _lost = true;

    private async Task<int[]?> WatchFocusAsync()
    {
        if (_window == 0 || _focus == 0 || _process == 0) return null;
        if (_shared == null || _shared.Ready.IsCompletedSuccessfully && !_shared.Ready.Result)
            _shared = new FocusNotifications();
        _notifications = _shared;
        _notifications.Changed += LoseFocus;
        try
        {
            if (!await _notifications.Ready.WaitAsync(TimeSpan.FromMilliseconds(750)) || _lost) return null;
            return await IdentifyAsync();
        }
        catch (TimeoutException) { return null; }
    }

    private async Task<int[]?> IdentifyAsync()
    {
        try { return await Task.Run(Identify).WaitAsync(TimeSpan.FromMilliseconds(750)); }
        catch (Exception)
        {
            // UI Automation providers are external processes. A timeout or unsupported control is preview-only.
            return null;
        }
    }

    private static bool ModifiersHeld() => Hotkeys.IsDown(0x10) || Hotkeys.IsDown(0x11) ||
        Hotkeys.IsDown(0x12) || Hotkeys.IsDown(0x5B) || Hotkeys.IsDown(0x5C);

    private static nint FocusOf(uint thread)
    {
        var info = new GuiThreadInfo { Size = (uint)Marshal.SizeOf<GuiThreadInfo>() };
        return thread != 0 && GetGUIThreadInfo(thread, ref info) && (info.Flags & 0x1e) == 0 ? info.Focus : 0;
    }

    // Windows x64 INPUT contains a 32-byte union, aligned after the 4-byte type.
    [StructLayout(LayoutKind.Explicit, Size = 40)]
    private struct Input
    {
        [FieldOffset(0)] public uint Type;
        [FieldOffset(8)] public ushort Key;
        [FieldOffset(10)] public ushort Scan;
        [FieldOffset(12)] public uint Flags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct GuiThreadInfo
    {
        public uint Size, Flags;
        public nint Active, Focus, Capture, MenuOwner, MoveSize, Caret;
        public int Left, Top, Right, Bottom;
    }

    [DllImport("user32.dll")]
    private static extern uint SendInput(uint count, Input[] events, int size);
    [DllImport("user32.dll")]
    internal static extern nint GetForegroundWindow();
    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(nint window, out uint process);
    [DllImport("user32.dll")]
    private static extern bool GetGUIThreadInfo(uint thread, ref GuiThreadInfo info);
}
