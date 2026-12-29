using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Interop;

namespace Keyless.App.Native;

// Keep a short-lived native snapshot. Never deserialize, log or transmit clipboard data.
// Leave unsupported formats alone, including when compatibility paste is requested.
internal sealed class PasteText : IDisposable
{
    private readonly List<(uint Format, nint Data)> _saved = [];
    private readonly nint _owner;
    private uint _sequence;
    private bool _restore;

    internal PasteText()
    {
        if (Application.Current.MainWindow is { } owner) _owner = new WindowInteropHelper(owner).Handle;
    }

    internal bool Current => _sequence != 0 && GetClipboardSequenceNumber() == _sequence && GetClipboardOwner() == _owner;

    private bool Snapshot()
    {
        long remaining = 32 * 1024 * 1024;
        uint format = 0;
        while (true)
        {
            format = EnumClipboardFormats(format);
            if (format == 0) return Marshal.GetLastWin32Error() == 0;
            // Windows synthesizes bitmap handles from DIB. Skip non-HGLOBAL formats.
            if (format == 2 && (IsClipboardFormatAvailable(8) || IsClipboardFormatAvailable(17))) continue;
            if (format is 2 or 3 or 9 or 14 or >= 0x80 and < 0xC000) return false;
            if (format >= 0xC000)
            {
                var name = new StringBuilder(128);
                GetClipboardFormatName(format, name, name.Capacity);
                if (name.ToString() is "Ole Private Data" or "DataObject") continue;
            }
            var source = GetClipboardData(format);
            if (source == 0) return false;
            var size = GlobalSize(source);
            if (size == 0 || size > (nuint)remaining) return false;
            remaining -= (long)size;
            var duplicate = OleDuplicateData(source, format, 2);
            if (duplicate == 0) return false;
            _saved.Add((format, duplicate));
        }
    }

    public bool Put(string text)
    {
        if (_owner == 0 || !OpenClipboard(_owner)) return false;
        try
        {
            _restore = Snapshot();
            if (!_restore) return false;
            if (!EmptyClipboard()) return false;
            // Exclude the temporary payload from Windows clipboard history and cloud sync.
            if (!Write(RegisterClipboardFormat("ExcludeClipboardContentFromMonitorProcessing"), new byte[4]) ||
                !Write(13, Encoding.Unicode.GetBytes(text.ReplaceLineEndings("\r\n") + '\0')))
            {
                if (_restore) Restore();
                return false;
            }
        }
        finally { CloseClipboard(); }
        _sequence = GetClipboardSequenceNumber();
        return Current;
    }

    private static bool Write(uint format, byte[] bytes)
    {
        if (format == 0) return false;
        nint memory = GlobalAlloc(2, (nuint)bytes.Length);
        if (memory == 0) return false;
        try
        {
            var pointer = GlobalLock(memory);
            if (pointer == 0) return false;
            try { Marshal.Copy(bytes, 0, pointer, bytes.Length); }
            finally { GlobalUnlock(memory); }
            if (SetClipboardData(format, memory) == 0) return false;
            memory = 0;
            return true;
        }
        finally { if (memory != 0) GlobalFree(memory); }
    }

    private void Restore()
    {
        if (!EmptyClipboard()) return;
        for (int i = 0; i < _saved.Count; i++)
        {
            var (format, data) = _saved[i];
            if (SetClipboardData(format, data) != 0) _saved[i] = (format, 0);
        }
    }

    internal async Task FinishAsync()
    {
        if (!_restore) return;
        // Give the receiving app time to consume Ctrl+V. Never undo a newer copy.
        await Task.Delay(350);
        for (int i = 0; i < 6 && Current; i++)
        {
            if (TryRestore()) break;
            await Task.Delay(50);
        }
    }

    private bool TryRestore()
    {
        if (!Current || !OpenClipboard(_owner)) return false;
        try { if (Current) Restore(); }
        finally { CloseClipboard(); }
        return true;
    }

    /// <summary>
    /// Sequence-number-verified safe Ctrl+C fallback for explicit user hotkey / Alt+RightClick
    /// in non-terminal, non-password apps (e.g. WeChat / Feishu) where UIA TextPattern is absent.
    /// Never reads stale clipboard content and never overwrites concurrent user copies.
    /// </summary>
    internal static string? CaptureSelectedTextViaCtrlC(Action sendCtrlC, Func<bool> stillTarget)
    {
        using var guard = new PasteText();
        if (guard._owner == 0 || !OpenClipboard(guard._owner)) return null;
        try
        {
            guard._restore = guard.Snapshot();
            if (!guard._restore) return null;
        }
        finally { CloseClipboard(); }

        uint seqBefore = GetClipboardSequenceNumber();
        sendCtrlC();

        uint seqAfter = seqBefore;
        for (int i = 0; i < 10; i++)
        {
            Thread.Sleep(15);
            if (!stillTarget()) return null;
            seqAfter = GetClipboardSequenceNumber();
            if (seqAfter != seqBefore) break;
        }

        if (seqAfter == seqBefore)
        {
            // Nothing was copied -> clear _restore so Dispose doesn't touch untouched clipboard.
            guard._restore = false;
            return null;
        }

        string? captured = null;
        if (OpenClipboard(guard._owner))
        {
            try
            {
                if (IsClipboardFormatAvailable(13))
                {
                    nint handle = GetClipboardData(13);
                    if (handle != 0)
                    {
                        nint ptr = GlobalLock(handle);
                        if (ptr != 0)
                        {
                            try { captured = Marshal.PtrToStringUni(ptr); }
                            finally { GlobalUnlock(handle); }
                        }
                    }
                }
                // Restore original snapshot ONLY if no newer concurrent copy happened
                if (GetClipboardSequenceNumber() == seqAfter)
                {
                    guard.Restore();
                    guard._restore = false;
                }
            }
            finally { CloseClipboard(); }
        }
        return captured;
    }

    public void Dispose()
    {
        if (_restore) TryRestore();
        foreach (var (_, data) in _saved)
            if (data != 0) GlobalFree(data);
        _saved.Clear();
    }

    [DllImport("ole32.dll")] private static extern nint OleDuplicateData(nint source, uint format, uint flags);
    [DllImport("kernel32.dll")] private static extern nuint GlobalSize(nint memory);
    [DllImport("kernel32.dll")] private static extern nint GlobalAlloc(uint flags, nuint size);
    [DllImport("kernel32.dll")] private static extern nint GlobalLock(nint memory);
    [DllImport("kernel32.dll")] private static extern bool GlobalUnlock(nint memory);
    [DllImport("kernel32.dll")] private static extern nint GlobalFree(nint memory);
    [DllImport("user32.dll")] private static extern bool OpenClipboard(nint owner);
    [DllImport("user32.dll")] private static extern nint GetClipboardOwner();
    [DllImport("user32.dll")] private static extern bool EmptyClipboard();
    [DllImport("user32.dll")] private static extern nint SetClipboardData(uint format, nint memory);
    [DllImport("user32.dll")] private static extern bool CloseClipboard();
    [DllImport("user32.dll")] private static extern uint GetClipboardSequenceNumber();
    [DllImport("user32.dll", SetLastError = true)] private static extern uint EnumClipboardFormats(uint format);
    [DllImport("user32.dll")] private static extern bool IsClipboardFormatAvailable(uint format);
    [DllImport("user32.dll")] private static extern nint GetClipboardData(uint format);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClipboardFormatName(uint format, StringBuilder name, int size);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern uint RegisterClipboardFormat(string name);
}
