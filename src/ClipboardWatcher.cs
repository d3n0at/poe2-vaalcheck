using System.Diagnostics;
using System.Runtime.InteropServices;

namespace VaalCheck;

public sealed class ClipboardWatcher : NativeWindow, IDisposable
{
    private const int WM_CLIPBOARDUPDATE = 0x031D;
    private const uint CF_UNICODETEXT = 13;
    private const uint GMEM_MOVEABLE = 0x0002;
    private static readonly IntPtr HWND_MESSAGE = new(-3);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool AddClipboardFormatListener(IntPtr hwnd);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RemoveClipboardFormatListener(IntPtr hwnd);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool OpenClipboard(IntPtr hWndNewOwner);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool CloseClipboard();

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool EmptyClipboard();

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr GetClipboardData(uint uFormat);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetClipboardData(uint uFormat, IntPtr hMem);

    [DllImport("user32.dll")]
    private static extern bool IsClipboardFormatAvailable(uint format);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr GlobalAlloc(uint uFlags, UIntPtr dwBytes);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr GlobalLock(IntPtr hMem);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GlobalUnlock(IntPtr hMem);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr GlobalFree(IntPtr hMem);

    private readonly Action<string, Stopwatch> _onClipboardText;
    private bool _isWriting;
    private string? _lastWritten;
    private bool _disposed;

    public ClipboardWatcher(Action<string, Stopwatch> onClipboardText)
    {
        _onClipboardText = onClipboardText;
        CreateHandle(new CreateParams { Parent = HWND_MESSAGE });
        AddClipboardFormatListener(Handle);
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == WM_CLIPBOARDUPDATE && !_isWriting)
        {
            var sw = Stopwatch.StartNew();
            var text = TryReadUnicodeText();
            if (text is not null && text != _lastWritten)
            {
                _onClipboardText(text, sw);
            }
        }
        base.WndProc(ref m);
    }

    public string? TryReadUnicodeText(int maxRetries = 8, int delayMs = 6)
    {
        if (!IsClipboardFormatAvailable(CF_UNICODETEXT))
        {
            return null;
        }

        for (int attempt = 0; attempt < maxRetries; attempt++)
        {
            if (OpenClipboard(Handle))
            {
                try
                {
                    var hData = GetClipboardData(CF_UNICODETEXT);
                    if (hData == IntPtr.Zero) return null;
                    var ptr = GlobalLock(hData);
                    if (ptr == IntPtr.Zero) return null;
                    try
                    {
                        return Marshal.PtrToStringUni(ptr);
                    }
                    finally
                    {
                        GlobalUnlock(hData);
                    }
                }
                finally
                {
                    CloseClipboard();
                }
            }
            Thread.Sleep(delayMs);
        }
        return null;
    }

    public bool TryWriteUnicodeText(string text, int maxRetries = 10, int delayMs = 6)
    {
        _isWriting = true;
        try
        {
            for (int attempt = 0; attempt < maxRetries; attempt++)
            {
                if (OpenClipboard(Handle))
                {
                    try
                    {
                        if (!EmptyClipboard()) continue;
                        var bytes = (text.Length + 1) * 2;
                        var hGlobal = GlobalAlloc(GMEM_MOVEABLE, (UIntPtr)bytes);
                        if (hGlobal == IntPtr.Zero) return false;
                        var ptr = GlobalLock(hGlobal);
                        if (ptr == IntPtr.Zero)
                        {
                            GlobalFree(hGlobal);
                            return false;
                        }
                        try
                        {
                            Marshal.Copy(text.ToCharArray(), 0, ptr, text.Length);
                            Marshal.WriteInt16(ptr, text.Length * 2, 0);
                        }
                        finally
                        {
                            GlobalUnlock(hGlobal);
                        }

                        if (SetClipboardData(CF_UNICODETEXT, hGlobal) == IntPtr.Zero)
                        {
                            GlobalFree(hGlobal);
                            return false;
                        }

                        _lastWritten = text;
                        return true;
                    }
                    finally
                    {
                        CloseClipboard();
                    }
                }
                Thread.Sleep(delayMs);
            }
            return false;
        }
        finally
        {
            _isWriting = false;
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (Handle != IntPtr.Zero)
        {
            RemoveClipboardFormatListener(Handle);
            DestroyHandle();
        }
    }
}
