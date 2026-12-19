using System.Runtime.InteropServices;
using System.Windows.Automation;
using Keyless.Core;

namespace Keyless.App.Native;

/// <summary>Delivery checks identity and editability only. Reading an explicit selection is a separate action.</summary>
internal sealed class InputTarget : IDisposable
{
    private readonly nint _window;
    private readonly nint _focus;
    private readonly uint _process;
    private readonly Task<int[]?> _identity;
    private readonly TaskCompletionSource _stopWatching = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private volatile bool _lost;
    internal bool LostFocus => _lost;
    private bool _attempted;
    public CorrectionSource? Source { get; private set; }

    // No live hook, COM reference or text is kept after delivery. The user must select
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
                    var element = AutomationElement.FocusedElement;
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
        _stopWatching.TrySetResult();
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
        var events = new Input[text.Length * 2];
        for (int i = 0; i < text.Length; ++i)
        {
            events[i * 2] = new Input { Type = 1, Scan = text[i], Flags = 4 };
            events[i * 2 + 1] = new Input { Type = 1, Scan = text[i], Flags = 4 | 2 };
        }
        cancellation.ThrowIfCancellationRequested();
        ObserveFocus();
        if (_lost) return DeliveryResult.FocusChanged;
        if (KeysHeld()) return DeliveryResult.ModifiersHeld;
        if (canStillInsert?.Invoke() == false) return DeliveryResult.ManualOnly;
        uint sent = SendInput((uint)events.Length, events, Marshal.SizeOf<Input>());
        if (sent == events.Length && text.Length <= 256) Source = new(_window, _focus, _process, now);
        return TextDelivery.Submission(sent, events.Length);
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

    private int[]? Identify()
    {
        var element = AutomationElement.FocusedElement;
        if (!IsEditable(element, _process)) return null;
        return element.GetRuntimeId() is { Length: > 0 } id ? id : null;
    }

    // WPF controls can share an HWND and emit only UI Automation notifications. Even
    // a switch away and back between two timer ticks must invalidate this session.
    // Subscribe and unsubscribe on the same background MTA, never on the dispatcher.
    internal static Action<string>? ProbeTiming { get; set; }
    private async Task<int[]?> WatchFocusAsync()
    {
        if (_window == 0 || _focus == 0 || _process == 0) return null;
        var clock = System.Diagnostics.Stopwatch.StartNew();
        void Mark(string stage) => ProbeTiming?.Invoke($"UIA {stage} after {clock.ElapsedMilliseconds} ms.");
        var ready = new TaskCompletionSource<int[]?>(TaskCreationOptions.RunContinuationsAsynchronously);
        _ = Task.Factory.StartNew(() =>
        {
            AutomationFocusChangedEventHandler changed = (_, _) => _lost = true;
            try
            {
                if (_stopWatching.Task.IsCompleted) return;
                Mark("subscribing");
                Automation.AddAutomationFocusChangedEventHandler(changed);
                try
                {
                    Mark("subscribed");
                    var id = Identify();
                    Mark(id == null ? "no editable target" : "verified");
                    ready.TrySetResult(id);
                    if (id != null) _stopWatching.Task.GetAwaiter().GetResult();
                }
                finally
                {
                    Mark("removing");
                    Automation.RemoveAutomationFocusChangedEventHandler(changed);
                    Mark("removed");
                }
            }
            catch (Exception ex) { Mark(ex.GetType().Name); }
            finally { ready.TrySetResult(null); }
        }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        // A cold out-of-process UI provider can take longer than a same-process control.
        // Capture stays in memory until the subscription and positive identity check complete.
        try { return await ready.Task.WaitAsync(TimeSpan.FromMilliseconds(2500)); }
        catch (TimeoutException)
        {
            Mark("timeout");
            _stopWatching.TrySetResult();
            return null;
        }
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
