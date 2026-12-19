using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Interop;

namespace Keyless.App.Native;

// Only called after explicit consent to overwrite the clipboard. Hold the clipboard lock
// until we have the sequence number of our own write. Never read the previous contents.
internal static class PasteText
{
    internal static uint Put(string text)
    {
        if (Application.Current.MainWindow is not { } owner) return 0;
        nint handle = new WindowInteropHelper(owner).Handle;
        if (handle == 0) return 0;
        var bytes = Encoding.Unicode.GetBytes(text + '\0');
        var memory = GlobalAlloc(2, (nuint)bytes.Length); // GMEM_MOVEABLE
        if (memory == 0) return 0;
        try
        {
            var pointer = GlobalLock(memory);
            if (pointer == 0) return 0;
            try { Marshal.Copy(bytes, 0, pointer, bytes.Length); }
            finally { GlobalUnlock(memory); }
            if (!OpenClipboard(handle)) return 0;
            try
            {
                if (!EmptyClipboard() || SetClipboardData(13, memory) == 0) return 0; // CF_UNICODETEXT
                memory = 0; // Windows owns it now.
                return GetClipboardSequenceNumber();
            }
            finally { CloseClipboard(); }
        }
        finally { if (memory != 0) GlobalFree(memory); }
    }

    [DllImport("kernel32.dll")] private static extern nint GlobalAlloc(uint flags, nuint size);
    [DllImport("kernel32.dll")] private static extern nint GlobalLock(nint memory);
    [DllImport("kernel32.dll")] private static extern bool GlobalUnlock(nint memory);
    [DllImport("kernel32.dll")] private static extern nint GlobalFree(nint memory);
    [DllImport("user32.dll")] private static extern bool OpenClipboard(nint owner);
    [DllImport("user32.dll")] private static extern bool EmptyClipboard();
    [DllImport("user32.dll")] private static extern nint SetClipboardData(uint format, nint memory);
    [DllImport("user32.dll")] private static extern bool CloseClipboard();
    [DllImport("user32.dll")] internal static extern uint GetClipboardSequenceNumber();
}
