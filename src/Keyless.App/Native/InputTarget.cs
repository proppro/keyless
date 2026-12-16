using System.Runtime.InteropServices;
using System.Windows.Automation;
using Keyless.Core;

namespace Keyless.App.Native;

/// <summary>Check identity and editability only. Never read the text of a focused control.</summary>
internal sealed class InputTarget
{
    private readonly nint _window;
    private readonly nint _focus;
    private readonly uint _process;
    private readonly Task<int[]?> _identity;
    private bool _lost;

    private InputTarget(nint window, nint focus, uint process)
    {
        _window = window;
        _focus = focus;
        _process = process;
        _identity = IdentifyAsync();
    }

    public static bool IsOwnWindow()
    {
        GetWindowThreadProcessId(GetForegroundWindow(), out var process);
        return process == Environment.ProcessId;
    }

    public static InputTarget Capture()
    {
        var window = GetForegroundWindow();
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

    public async Task<DeliveryResult> TryInsertAsync(string text, CancellationToken cancellation)
    {
        if (!TextDelivery.CanType(text)) return DeliveryResult.ManualOnly;
        ObserveFocus();
        if (_lost) return DeliveryResult.FocusChanged;
        var before = await _identity;
        if (before is null) return DeliveryResult.CannotVerify;

        // The shortcut can still be held down when a short phrase is already decoded.
        for (int i = 0; i < 40 && ModifiersHeld(); i++) await Task.Delay(20, cancellation);
        if (ModifiersHeld()) return DeliveryResult.ModifiersHeld;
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
        if (ModifiersHeld()) return DeliveryResult.ModifiersHeld;
        uint sent = SendInput((uint)events.Length, events, Marshal.SizeOf<Input>());
        return sent == events.Length ? DeliveryResult.Inserted : DeliveryResult.Incomplete;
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
                    || element.Current.IsPassword || !element.Current.IsEnabled) return null;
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
        return thread != 0 && GetGUIThreadInfo(thread, ref info) ? info.Focus : 0;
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
