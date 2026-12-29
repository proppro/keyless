using System.Runtime.InteropServices;
using System.Windows.Interop;
using Keyless.Core;

namespace Keyless.App.Native;

internal sealed record ShortcutSpec(Shortcut Value, string Label, uint Modifiers, uint Key)
{
    public override string ToString() => Label;

    public static readonly ShortcutSpec[] All =
    [
        new(Shortcut.CtrlAltSpace, "Ctrl + Alt + 空格", 3, 0x20),
        new(Shortcut.CtrlAltV, "Ctrl + Alt + V", 3, 0x56),
        new(Shortcut.CtrlShiftSpace, "Ctrl + Shift + 空格", 6, 0x20),
        new(Shortcut.F8, "F8", 0, 0x77),
        new(Shortcut.F9, "F9", 0, 0x78)
    ];

    public static ShortcutSpec Get(Shortcut key) => All.First(item => item.Value == key);
}

internal sealed class Hotkeys : IDisposable
{
    private const int DictateId = 0x3830;
    private const int LearnId = 0x3832;
    private const int CancelId = 0x3831;
    private const int HotkeyMessage = 0x0312;
    private const uint NoRepeat = 0x4000;
    private readonly HwndSource _source;
    private readonly nint _handle;
    private ShortcutSpec? _active;

    public event Action? Dictate;
    public event Action? Cancel;
    public event Action? Learn;
    public bool CanLearn { get; private set; }
    public string RememberLabel { get; private set; } = "";

    public bool SetLearn(bool enabled, string? preferred = null)
    {
        if (enabled && CanLearn && (string.IsNullOrWhiteSpace(preferred) ||
            RememberLabel.Replace(" ", "").Equals(preferred.Replace(" ", ""), StringComparison.OrdinalIgnoreCase)))
            return true;

        if (CanLearn)
        {
            UnregisterHotKey(_handle, LearnId);
            CanLearn = false;
            RememberLabel = "";
        }

        if (!enabled) return true;

        (uint Mod, uint Vk, string Label)[] all =
        [
            (NoRepeat | 0x07, 0x52, "Ctrl + Alt + Shift + R"),
            (NoRepeat | 0x01, 0x52, "Alt + R"),
            (NoRepeat | 0x03, 0x4B, "Ctrl + Alt + K"),
            (NoRepeat | 0x07, 0x4B, "Ctrl + Alt + Shift + K")
        ];

        string prefKey = (preferred ?? "").Replace(" ", "");
        var ordered = all.OrderByDescending(c => c.Label.Replace(" ", "").Equals(prefKey, StringComparison.OrdinalIgnoreCase) ? 1 : 0);
        foreach (var (mod, vk, label) in ordered)
        {
            if (RegisterHotKey(_handle, LearnId, mod, vk))
            {
                CanLearn = true;
                RememberLabel = label;
                return true;
            }
        }
        return false;
    }
    public bool Ready => _active is not null;
    public bool CanCancel { get; private set; }
    public bool IsTriggerDown => _active is not null && IsDown((int)_active.Key);

    public Hotkeys(nint window)
    {
        _handle = window;
        _source = HwndSource.FromHwnd(window)!;
        _source.AddHook(HandleMessage);
    }

    public bool Bind(Shortcut shortcut)
    {
        if (_active?.Value == shortcut) return true;
        var previous = _active;
        Unbind();
        var next = ShortcutSpec.Get(shortcut);
        if (RegisterHotKey(_handle, DictateId, next.Modifiers | NoRepeat, next.Key))
        {
            _active = next;
            return true;
        }
        if (previous is not null && RegisterHotKey(_handle, DictateId, previous.Modifiers | NoRepeat, previous.Key))
            _active = previous;
        return false;
    }

    public void SetCancel(bool enabled)
    {
        if (enabled == CanCancel) return;
        if (enabled) CanCancel = RegisterHotKey(_handle, CancelId, NoRepeat, 0x1B);
        else
        {
            UnregisterHotKey(_handle, CancelId);
            CanCancel = false;
        }
    }

    private nint HandleMessage(nint hwnd, int message, nint wParam, nint lParam, ref bool handled)
    {
        if (message != HotkeyMessage) return 0;
        if (wParam == DictateId && Ready)
        {
            handled = true;
            Dictate?.Invoke();
        }
        else if (wParam == LearnId && CanLearn)
        {
            handled = true;
            Learn?.Invoke();
        }
        else if (wParam == CancelId && CanCancel)
        {
            handled = true;
            Cancel?.Invoke();
        }
        return 0;
    }

    private void Unbind()
    {
        if (_active is not null) UnregisterHotKey(_handle, DictateId);
        _active = null;
    }

    public void Dispose()
    {
        SetLearn(false);
        SetCancel(false);
        Unbind();
        _source.RemoveHook(HandleMessage);
    }

    // Check only the selected trigger while in hold mode and the standard modifier keys at insertion.
    internal static bool IsDown(int key) => (GetAsyncKeyState(key) & 0x8000) != 0;

    [DllImport("user32.dll")]
    private static extern bool RegisterHotKey(nint hwnd, int id, uint modifiers, uint key);
    [DllImport("user32.dll")]
    private static extern bool UnregisterHotKey(nint hwnd, int id);
    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int key);
}
