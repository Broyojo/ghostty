// Global keybinds (keybind = global:...): a low-level keyboard hook that
// gives key presses to libghostty while another app is in the foreground,
// like the macOS app's event tap. Only installed when the config has
// global keybinds. When Ghostty itself is in front, terminals see the keys
// and handle global bindings as usual.
using System.Runtime.InteropServices;
using Ghostty.Interop;

namespace Ghostty;

internal static unsafe partial class GlobalKeys
{
    private const int WH_KEYBOARD_LL = 13;
    private const int WM_KEYDOWN = 0x0100, WM_SYSKEYDOWN = 0x0104;
    private const uint LLKHF_EXTENDED = 0x01;

    [StructLayout(LayoutKind.Sequential)]
    private struct KBDLLHOOKSTRUCT
    {
        public uint vkCode, scanCode, flags, time;
        public nint dwExtraInfo;
    }

    [LibraryImport("user32.dll")]
    private static partial nint SetWindowsHookExW(int id, delegate* unmanaged<int, nint, nint, nint> proc, nint module, uint thread);

    [LibraryImport("user32.dll")]
    private static partial int UnhookWindowsHookEx(nint hook);

    [LibraryImport("user32.dll")]
    private static partial nint CallNextHookEx(nint hook, int code, nint wParam, nint lParam);

    [LibraryImport("user32.dll")]
    private static partial uint GetWindowThreadProcessId(nint hwnd, out uint pid);

    [LibraryImport("kernel32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint GetModuleHandleW(string? name);

    private static nint _hook;

    /// <summary>Install or remove the hook to match the config.</summary>
    public static void Update()
    {
        bool want = GhosttyRuntime.App != 0 && Native.ghostty_app_has_global_keybinds(GhosttyRuntime.App) != 0;
        if (want && _hook == 0)
        {
            _hook = SetWindowsHookExW(WH_KEYBOARD_LL, &Hook, GetModuleHandleW(null), 0);
            if (_hook == 0) Log.Warn($"global keybinds unavailable: SetWindowsHookEx failed ({Marshal.GetLastPInvokeError()})");
        }
        else if (!want && _hook != 0)
        {
            UnhookWindowsHookEx(_hook);
            _hook = 0;
        }
    }

    private static bool OurAppIsInFront()
    {
        GetWindowThreadProcessId(Win32.GetForegroundWindow(), out uint pid);
        return pid == (uint)Environment.ProcessId;
    }

    [UnmanagedCallersOnly]
    private static nint Hook(int code, nint wParam, nint lParam)
    {
        try
        {
            if (code >= 0 && (wParam == WM_KEYDOWN || wParam == WM_SYSKEYDOWN)
                && GhosttyRuntime.App != 0 && !OurAppIsInFront())
            {
                var k = (KBDLLHOOKSTRUCT*)lParam;
                if (Handle(k->vkCode, k->scanCode, (k->flags & LLKHF_EXTENDED) != 0))
                    return 1; // swallowed
            }
        }
        catch (Exception e)
        {
            Log.Error($"global key hook failed: {e}");
        }
        return CallNextHookEx(_hook, code, wParam, lParam);
    }

    private static bool Handle(uint vk, uint scan, bool extended)
    {
        var mods = Mods.None;
        if (Win32.IsAsyncDown(Win32.VK_SHIFT)) mods |= Mods.Shift;
        if (Win32.IsAsyncDown(Win32.VK_CONTROL)) mods |= Mods.Ctrl;
        if (Win32.IsAsyncDown(Win32.VK_MENU)) mods |= Mods.Alt;
        if (Win32.IsAsyncDown(Win32.VK_LWIN) || Win32.IsAsyncDown(Win32.VK_RWIN)) mods |= Mods.Super;

        // Text as if no modifiers were down, which is what bindings match.
        byte* state = stackalloc byte[256];
        var text = Win32.KeyText(vk, scan, state);
        uint unshifted = text is { Length: > 0 } ? (uint)char.ConvertToUtf32(text, 0) : 0;

        var key = new InputKey
        {
            Action = InputAction.Press,
            Mods = mods,
            Keycode = extended ? 0xE000u | scan : scan,
            UnshiftedCodepoint = unshifted,
        };
        return Native.ghostty_app_key(GhosttyRuntime.App, key) != 0;
    }
}
