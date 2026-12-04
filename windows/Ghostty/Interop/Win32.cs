// The few Win32 calls the app needs directly: keyboard layout translation
// (text for a key press) and the synchronous clipboard.
using System.Runtime.InteropServices;

namespace Ghostty.Interop;

internal static unsafe class Win32
{
    [DllImport("user32.dll")]
    public static extern uint GetDpiForWindow(nint hwnd);

    [DllImport("user32.dll")]
    public static extern nint GetForegroundWindow();

    [DllImport("user32.dll")] private static extern int SetForegroundWindow(nint hwnd);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint hwnd, nint pid);
    [DllImport("user32.dll")] private static extern int AttachThreadInput(uint attach, uint to, int on);
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();

    /// <summary>
    /// Make a window the foreground window even when another app is in front
    /// (Windows only lets the app with the last input do that, and a global
    /// hotkey's hook doesn't count): briefly share input state with the
    /// foreground thread.
    /// </summary>
    public static void ForceForeground(nint hwnd)
    {
        nint fg = GetForegroundWindow();
        if (fg == hwnd) return;
        uint fgThread = GetWindowThreadProcessId(fg, 0), us = GetCurrentThreadId();
        bool attached = fgThread != 0 && fgThread != us && AttachThreadInput(us, fgThread, 1) != 0;
        SetForegroundWindow(hwnd);
        if (attached) AttachThreadInput(us, fgThread, 0);
    }

    [DllImport("user32.dll")]
    public static extern int MessageBeep(uint type);
    public const uint MB_OK = 0;

    [StructLayout(LayoutKind.Sequential)]
    private struct FLASHWINFO
    {
        public uint cbSize;
        public nint hwnd;
        public uint dwFlags;
        public uint uCount;
        public uint dwTimeout;
    }

    [DllImport("user32.dll")]
    private static extern int FlashWindowEx(ref FLASHWINFO info);

    /// <summary>Flash the taskbar button until the window comes to the foreground.</summary>
    public static void FlashUntilForeground(nint hwnd)
    {
        const uint FLASHW_TRAY = 2, FLASHW_TIMERNOFG = 12;
        var info = new FLASHWINFO
        {
            cbSize = (uint)sizeof(FLASHWINFO),
            hwnd = hwnd,
            dwFlags = FLASHW_TRAY | FLASHW_TIMERNOFG,
        };
        FlashWindowEx(ref info);
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern nint ShellExecuteW(nint hwnd, string? verb, string file, string? args, string? dir, int show);

    /// <summary>Open a file with its associated app; false if there is none.</summary>
    public static bool ShellOpen(string path, string? args = null) =>
        ShellExecuteW(0, args == null ? "open" : null, path, args, null, 1) > 32;

    [DllImport("user32.dll")] public static extern int GetKeyboardState(byte* state);
    [DllImport("user32.dll")] public static extern short GetKeyState(int vk);
    [DllImport("user32.dll")] public static extern nint GetKeyboardLayout(uint threadId);
    [DllImport("user32.dll")]
    public static extern int ToUnicodeEx(uint vk, uint scanCode, byte* keyState, char* buf, int bufLen, uint flags, nint layout);

    [DllImport("user32.dll")] private static extern int OpenClipboard(nint owner);
    [DllImport("user32.dll")] private static extern int CloseClipboard();
    [DllImport("user32.dll")] private static extern int EmptyClipboard();
    [DllImport("user32.dll")] private static extern nint GetClipboardData(uint format);
    [DllImport("user32.dll")] private static extern nint SetClipboardData(uint format, nint mem);
    [DllImport("kernel32.dll")] private static extern nint GlobalAlloc(uint flags, nuint bytes);
    [DllImport("kernel32.dll")] private static extern nint GlobalFree(nint mem);
    [DllImport("kernel32.dll")] private static extern void* GlobalLock(nint mem);
    [DllImport("kernel32.dll")] private static extern int GlobalUnlock(nint mem);

    private const uint CF_UNICODETEXT = 13;
    private const uint GMEM_MOVEABLE = 0x0002;

    public const int VK_SHIFT = 0x10, VK_CONTROL = 0x11, VK_MENU = 0x12, VK_CAPITAL = 0x14;
    public const int VK_LWIN = 0x5B, VK_RWIN = 0x5C, VK_NUMLOCK = 0x90;
    public const int VK_LSHIFT = 0xA0, VK_RSHIFT = 0xA1, VK_LCONTROL = 0xA2, VK_RCONTROL = 0xA3;
    public const int VK_LMENU = 0xA4, VK_RMENU = 0xA5;
    public const int VK_PACKET = 0xE7, VK_PROCESSKEY = 0xE5;

    public static bool IsDown(int vk) => (GetKeyState(vk) & 0x8000) != 0;

    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int vk);

    /// <summary>Whether a key is down right now, regardless of which thread has focus.</summary>
    public static bool IsAsyncDown(int vk) => (GetAsyncKeyState(vk) & 0x8000) != 0;

    [StructLayout(LayoutKind.Sequential)]
    public struct POINT { public int X, Y; }

    [StructLayout(LayoutKind.Sequential)]
    public struct RECT { public int Left, Top, Right, Bottom; }

    /// <summary>The window with keyboard focus on this thread.</summary>
    [DllImport("user32.dll")] public static extern nint GetFocus();

    [DllImport("user32.dll")] public static extern int ClientToScreen(nint hwnd, ref POINT p);
    [DllImport("user32.dll")] public static extern int ScreenToClient(nint hwnd, ref POINT p);

    [DllImport("user32.dll", EntryPoint = "GetCursorPos")] private static extern int GetCursorPosNative(out POINT p);
    public static bool GetCursorPos(out POINT p) => GetCursorPosNative(out p) != 0;
    public static bool IsToggled(int vk) => (GetKeyState(vk) & 1) != 0;

    /// <summary>
    /// The text a key produces with the given keyboard state, without
    /// changing the system's dead-key state (flag 4). Returns null for keys
    /// that produce no text and for dead keys.
    /// </summary>
    public static string? KeyText(uint vk, uint scanCode, byte* state) =>
        KeyText(vk, scanCode, state, out _);

    /// <summary>As above; <paramref name="dead"/> is set for a dead key, and the text is its accent.</summary>
    public static string? KeyText(uint vk, uint scanCode, byte* state, out bool dead)
    {
        char* buf = stackalloc char[8];
        int n = ToUnicodeEx(vk, scanCode, state, buf, 8, 4, GetKeyboardLayout(0));
        dead = n < 0;
        if (dead) return new string(buf, 0, 1);
        return n > 0 ? new string(buf, 0, n) : null;
    }

    public static string? GetClipboardText(nint owner)
    {
        // Another process can hold the clipboard briefly; retry a little.
        for (int attempt = 0; attempt < 10; attempt++)
        {
            if (OpenClipboard(owner) != 0) break;
            if (attempt == 9) return null;
            Thread.Sleep(10);
        }
        try
        {
            nint h = GetClipboardData(CF_UNICODETEXT);
            if (h == 0) return FilesOnClipboard();
            char* p = (char*)GlobalLock(h);
            if (p == null) return null;
            try { return new string(p); }
            finally { GlobalUnlock(h); }
        }
        finally { CloseClipboard(); }
    }

    private const uint CF_HDROP = 15;

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern uint DragQueryFileW(nint drop, uint index, char* file, uint size);

    /// <summary>Files copied in Explorer, as quoted paths (with the clipboard open).</summary>
    private static string? FilesOnClipboard()
    {
        nint drop = GetClipboardData(CF_HDROP);
        if (drop == 0) return null;
        uint count = DragQueryFileW(drop, uint.MaxValue, null, 0);
        var paths = new List<string>();
        for (uint i = 0; i < count; i++)
        {
            uint len = DragQueryFileW(drop, i, null, 0);
            var buf = new char[len + 1];
            fixed (char* b = buf) DragQueryFileW(drop, i, b, len + 1);
            paths.Add(new string(buf, 0, (int)len));
        }
        return paths.Count == 0 ? null : ShellPaths.Join(paths);
    }

    public static bool SetClipboardText(nint owner, string text)
    {
        nuint bytes = (nuint)((text.Length + 1) * sizeof(char));
        nint mem = GlobalAlloc(GMEM_MOVEABLE, bytes);
        if (mem == 0) return false;
        char* dst = (char*)GlobalLock(mem);
        fixed (char* src = text)
        {
            Buffer.MemoryCopy(src, dst, (long)bytes, text.Length * sizeof(char));
        }
        dst[text.Length] = '\0';
        GlobalUnlock(mem);

        for (int attempt = 0; attempt < 10; attempt++)
        {
            if (OpenClipboard(owner) != 0) break;
            if (attempt == 9) { GlobalFree(mem); return false; }
            Thread.Sleep(10);
        }
        try
        {
            EmptyClipboard();
            if (SetClipboardData(CF_UNICODETEXT, mem) == 0) { GlobalFree(mem); return false; }
            return true; // The clipboard owns mem now.
        }
        finally { CloseClipboard(); }
    }
}
