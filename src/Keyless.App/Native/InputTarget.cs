using System.Runtime.InteropServices;
using System.Windows.Automation;
using Keyless.Core;

namespace Keyless.App.Native;

/// <summary>Check identity and editability only. Never read the text of a focused control.</summary>
internal sealed class InputTarget : IDisposable
{
    private readonly nint _window;
    private readonly nint _focus;
    private readonly uint _process;
    private readonly Task<int[]?> _identity;
    private bool _lost, _attempted;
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
        _identity = _focusHook == 0 || _foregroundHook == 0 ? Task.FromResult<int[]?>(null) : IdentifyAsync();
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
        _lost = _window == 0 || _window != GetForegroundWindow() || _process != process
            || _focus == 0 || _focus != FocusOf(thread);
    }

    public async Task<DeliveryResult> TryInsertAsync(string text, CancellationToken cancellation, Func<bool>? triggerDown = null)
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
        uint sent = SendInput((uint)events.Length, events, Marshal.SizeOf<Input>());
        return TextDelivery.Submission(sent, events.Length);
    }

    private async Task<int[]?> IdentifyAsync()
    {
        if (_window == 0 || _focus == 0 || _process == 0) return null;
        try
        {
            return await Task.Run(() =>
            {
                var element = AutomationElement.FocusedElement;
                if (element is null || element.Current.ProcessId != _process
                    || element.GetCurrentPropertyValue(AutomationElement.IsPasswordProperty, true) is not false
                    || !element.Current.HasKeyboardFocus || !element.Current.IsEnabled) return null;
                var type = element.Current.ControlType;
                if (type != ControlType.Edit && type != ControlType.Document && type != ControlType.ComboBox)
                    return null;
                if (element.TryGetCurrentPattern(ValuePattern.Pattern, out var value))
                {
                    if (((ValuePattern)value).Current.IsReadOnly) return null;
                }
                else if (element.TryGetCurrentPattern(TextPattern.Pattern, out var pattern))
                {
                    var ranges = ((TextPattern)pattern).GetSelection();
                    if (ranges.Length != 1 || ranges[0].GetAttributeValue(TextPattern.IsReadOnlyAttribute) is not false)
                        return null;
                }
                else return null;
                return element.GetRuntimeId() is { Length: > 0 } id ? id : null;
            }).WaitAsync(TimeSpan.FromMilliseconds(750));
        }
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
