// Bindings to libghostty (include/ghostty.h). Everything here is blittable
// so calls need no marshalling. Struct layouts must match the C header;
// AssertLayout checks the sizes against the x64 values from the header.
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Ghostty.Interop;

internal enum PlatformTag : int { Invalid = 0, MacOS = 1, IOS = 2, Windows = 3 }

internal enum SurfaceContext : int { Window = 0, Tab = 1, Split = 2 }

internal enum TargetTag : int { App = 0, Surface = 1 }

internal enum ActionTag : int
{
    Quit = 0,
    NewWindow = 1,
    NewTab = 2,
    CloseTab = 3,
    NewSplit = 4,
    CloseAllWindows = 5,
    ToggleMaximize = 6,
    ToggleFullscreen = 7,
    ToggleTabOverview = 8,
    ToggleWindowDecorations = 9,
    ToggleQuickTerminal = 10,
    ToggleCommandPalette = 11,
    ToggleVisibility = 12,
    ToggleBackgroundOpacity = 13,
    MoveTab = 14,
    GotoTab = 15,
    GotoSplit = 16,
    GotoWindow = 17,
    ResizeSplit = 18,
    EqualizeSplits = 19,
    ToggleSplitZoom = 20,
    PresentTerminal = 21,
    SizeLimit = 22,
    ResetWindowSize = 23,
    InitialSize = 24,
    CellSize = 25,
    Scrollbar = 26,
    Render = 27,
    Inspector = 28,
    ShowGtkInspector = 29,
    RenderInspector = 30,
    ExportTerminalIo = 31,
    DesktopNotification = 32,
    SetTitle = 33,
    SetTabTitle = 34,
    SetWindowTitle = 35,
    PromptTitle = 36,
    Pwd = 37,
    MouseShape = 38,
    MouseVisibility = 39,
    MouseOverLink = 40,
    RendererHealth = 41,
    OpenConfig = 42,
    QuitTimer = 43,
    FloatWindow = 44,
    SecureInput = 45,
    KeySequence = 46,
    KeyTable = 47,
    ColorChange = 48,
    ReloadConfig = 49,
    ConfigChange = 50,
    CloseWindow = 51,
    RingBell = 52,
    SelectionChanged = 53,
    Undo = 54,
    Redo = 55,
    CheckForUpdates = 56,
    OpenUrl = 57,
    ShowChildExited = 58,
    ProgressReport = 59,
    ShowOnScreenKeyboard = 60,
    CommandFinished = 61,
    StartSearch = 62,
    EndSearch = 63,
    SearchTotal = 64,
    SearchSelected = 65,
    Readonly = 66,
    CopyTitleToClipboard = 67,
    MoveTabToNewWindow = 68,
    ResizeWindow = 69,
    SetWindowTheme = 70,
}

internal enum CloseTabMode : int { This = 0, Other = 1, Right = 2 }

internal enum GotoTab : int { Previous = -1, Next = -2, Last = -3 }

internal enum PromptTitle : int { Surface = 0, Tab = 1, Window = 2 }

internal enum ProgressState : int { Remove = 0, Set = 1, Error = 2, Indeterminate = 3, Pause = 4 }

[Flags]
internal enum BellFeatures : uint { System = 1, Audio = 2, Attention = 4, Title = 8, Border = 16 }

internal enum SplitDirection : int { Right = 0, Down = 1, Left = 2, Up = 3 }

internal enum GotoSplit : int { Previous = 0, Next = 1, Up = 2, Left = 3, Down = 4, Right = 5 }

internal enum ResizeSplitDirection : int { Up = 0, Down = 1, Left = 2, Right = 3 }

internal enum MouseShape : int
{
    Default = 0, ContextMenu, Help, Pointer, Progress, Wait, Cell, Crosshair,
    Text, VerticalText, Alias, Copy, Move, NoDrop, NotAllowed, Grab, Grabbing,
    AllScroll, ColResize, RowResize, NResize, EResize, SResize, WResize,
    NeResize, NwResize, SeResize, SwResize, EwResize, NsResize, NeswResize,
    NwseResize, ZoomIn, ZoomOut,
}

internal enum InputAction : int { Release = 0, Press = 1, Repeat = 2 }

[Flags]
internal enum Mods : int
{
    None = 0,
    Shift = 1 << 0,
    Ctrl = 1 << 1,
    Alt = 1 << 2,
    Super = 1 << 3,
    Caps = 1 << 4,
    Num = 1 << 5,
    ShiftRight = 1 << 6,
    CtrlRight = 1 << 7,
    AltRight = 1 << 8,
    SuperRight = 1 << 9,
}

internal enum MouseState : int { Release = 0, Press = 1 }

internal enum MouseButton : int { Unknown = 0, Left, Right, Middle, Four, Five }

internal enum ClipboardKind : int { Standard = 0, Selection = 1, Primary = 2 }

internal enum ClipboardReadResult : int { Started = 0, Unavailable = 1, Unsupported = 2 }

internal enum ClipboardRequest : int
{
    Paste = 0, Osc52Read = 1, Osc52Write = 2, KittyRead = 3, KittyWrite = 4, List = 5,
}

// ghostty_target_s
[StructLayout(LayoutKind.Sequential)]
internal struct Target
{
    public TargetTag Tag;
    public nint Surface;
}

// ghostty_action_s (GhosttyAction): a tag plus a 24-byte union. The accessors below read
// the union members the app handles.
[StructLayout(LayoutKind.Explicit, Size = 32)]
internal unsafe struct GhosttyAction
{
    [FieldOffset(0)] public ActionTag Tag;
    [FieldOffset(8)] public int Int0;
    [FieldOffset(8)] public ushort U16At8;  // resize_split.amount
    [FieldOffset(8)] public nint Nint8;     // move_tab.amount, config_change.config
    [FieldOffset(8)] public byte Byte8;     // reload_config.soft
    [FieldOffset(12)] public int Int12;     // resize_split.direction
    [FieldOffset(12)] public sbyte SByte12; // progress_report.progress
    [FieldOffset(16)] public nuint Size16;  // mouse_over_link.len
    [FieldOffset(8)] public byte* Ptr0;
    [FieldOffset(16)] public byte* Ptr1;
    [FieldOffset(24)] public nuint Size2;
}

// ghostty_string_s
[StructLayout(LayoutKind.Sequential)]
internal unsafe struct GhosttyString
{
    public byte* Ptr;
    public nuint Len;
    public byte Sentinel;
    public override string ToString() => Ptr == null ? "" : System.Text.Encoding.UTF8.GetString(Ptr, (int)Len);
}

// ghostty_command_s: one command-palette-entry.
[StructLayout(LayoutKind.Sequential)]
internal unsafe struct Command
{
    public byte* ActionKey;
    public byte* Action;
    public byte* Title;
    public byte* Description;
}

// ghostty_config_command_list_s
[StructLayout(LayoutKind.Sequential)]
internal unsafe struct CommandList
{
    public Command* Commands;
    public nuint Len;
}

internal enum TriggerTag : int { Physical = 0, Unicode = 1, CatchAll = 2 }

// ghostty_input_trigger_s
[StructLayout(LayoutKind.Sequential)]
internal struct Trigger
{
    public TriggerTag Tag;
    public uint Key; // physical: ghostty_input_key_e, unicode: codepoint
    public Mods Mods;

    public bool IsNone => Tag == TriggerTag.Physical && Key == 0;

    /// <summary>A shortcut label like "Ctrl+Shift+P", or null if unbound.</summary>
    public override string? ToString()
    {
        if (IsNone || Tag == TriggerTag.CatchAll) return null;
        var parts = new List<string>();
        if (Mods.HasFlag(Mods.Ctrl)) parts.Add("Ctrl");
        if (Mods.HasFlag(Mods.Alt)) parts.Add("Alt");
        if (Mods.HasFlag(Mods.Shift)) parts.Add("Shift");
        if (Mods.HasFlag(Mods.Super)) parts.Add("Win");
        string key = Tag == TriggerTag.Unicode
            ? char.ConvertFromUtf32((int)Key).ToUpperInvariant()
            : Key < KeyNames.Names.Length ? KeyNames.Names[Key] : "?";
        if (key.Length == 0) return null;
        parts.Add(key);
        return string.Join("+", parts);
    }
}

// ghostty_config_color_s
[StructLayout(LayoutKind.Sequential)]
internal struct ConfigColor
{
    public byte R, G, B;
    public global::Windows.UI.Color ToColor(byte alpha = 0xff) => global::Windows.UI.Color.FromArgb(alpha, R, G, B);
}

// ghostty_runtime_config_s
[StructLayout(LayoutKind.Sequential)]
internal unsafe struct RuntimeConfig
{
    public void* Userdata;
    public byte SupportsSelectionClipboard;
    public delegate* unmanaged<void*, void> WakeupCb;
    public delegate* unmanaged<nint, Target, GhosttyAction, byte> ActionCb;
    public delegate* unmanaged<void*, ClipboardKind, void*, byte**, nuint, byte, ClipboardReadResult> ReadClipboardCb;
    public delegate* unmanaged<void*, ClipboardConfirm*, void*, ClipboardRequest, void> ConfirmReadClipboardCb;
    public delegate* unmanaged<void*, ClipboardKind, ClipboardContent*, nuint, byte, void> WriteClipboardCb;
    public delegate* unmanaged<void*, byte, void> CloseSurfaceCb;
}

// ghostty_env_var_s
[StructLayout(LayoutKind.Sequential)]
internal unsafe struct EnvVar
{
    public byte* Key;
    public byte* Value;
}

// ghostty_surface_config_s
[StructLayout(LayoutKind.Sequential)]
internal unsafe struct SurfaceConfig
{
    public PlatformTag PlatformTag;
    public nint Platform; // ghostty_platform_u: one pointer (the HWND on Windows)
    public void* Userdata;
    public double ScaleFactor;
    public float FontSize;
    public byte* WorkingDirectory;
    public byte* Command;
    public EnvVar* EnvVars;
    public nuint EnvVarCount;
    public byte* InitialInput;
    public byte WaitAfterCommand;
    public SurfaceContext Context;
}

// ghostty_input_key_s
[StructLayout(LayoutKind.Sequential)]
internal unsafe struct InputKey
{
    public InputAction Action;
    public Mods Mods;
    public Mods ConsumedMods;
    public uint Keycode;
    public byte* Text;
    public uint UnshiftedCodepoint;
    public byte Composing;
}

// ghostty_clipboard_content_s
[StructLayout(LayoutKind.Sequential)]
internal unsafe struct ClipboardContent
{
    public byte* Mime;
    public byte* Data;
    public nuint Len;
}

// ghostty_clipboard_complete_s
[StructLayout(LayoutKind.Sequential)]
internal unsafe struct ClipboardComplete
{
    public ClipboardContent* Contents;
    public nuint ContentsLen;
    public byte** Available;
    public nuint AvailableLen;
    public byte Confirmed;
    public byte Remember;
}

// ghostty_clipboard_confirm_s
[StructLayout(LayoutKind.Sequential)]
internal unsafe struct ClipboardConfirm
{
    public ClipboardContent* Contents;
    public nuint ContentsLen;
    public byte** Available;
    public nuint AvailableLen;
    public byte* Name;
    public byte CanRemember;
}

// ghostty_surface_frame_s
[StructLayout(LayoutKind.Sequential)]
internal unsafe struct SurfaceFrame
{
    public uint Width;
    public uint Height;
    public byte* Pixels;
    public void* Internal;
}

// ghostty_surface_size_s
[StructLayout(LayoutKind.Sequential)]
internal struct SurfaceSize
{
    public ushort Columns;
    public ushort Rows;
    public uint WidthPx;
    public uint HeightPx;
    public uint CellWidthPx;
    public uint CellHeightPx;
}

// ghostty_diagnostic_s
[StructLayout(LayoutKind.Sequential)]
internal unsafe struct Diagnostic
{
    public byte* Message;
}

internal static unsafe class Native
{
    private const string Lib = "ghostty";

    /// <summary>Fail fast if a struct here doesn't match the C layout.</summary>
    public static void AssertLayout()
    {
        Check<Target>(16);
        Check<GhosttyAction>(32);
        Check<RuntimeConfig>(64);
        Check<SurfaceConfig>(88);
        Check<InputKey>(32);
        Check<ClipboardContent>(24);
        Check<ClipboardComplete>(40);
        Check<SurfaceFrame>(24);
        Check<SurfaceSize>(20);
        Check<EnvVar>(16);
        Check<GhosttyString>(24);
        Check<Command>(32);
        Check<CommandList>(16);
        Check<Trigger>(12);

        static void Check<T>(int size) where T : unmanaged
        {
            if (sizeof(T) != size)
                throw new InvalidOperationException(
                    $"{typeof(T).Name} is {sizeof(T)} bytes, ghostty.h says {size}");
        }
    }

    [DllImport(Lib)] public static extern int ghostty_init(nuint argc, byte** argv);

    [DllImport(Lib)] public static extern nint ghostty_config_new();
    [DllImport(Lib)] public static extern void ghostty_config_free(nint config);
    [DllImport(Lib)] public static extern void ghostty_config_load_default_files(nint config);
    [DllImport(Lib)] public static extern void ghostty_config_load_recursive_files(nint config);
    [DllImport(Lib)] public static extern void ghostty_config_finalize(nint config);
    [DllImport(Lib)] public static extern uint ghostty_config_diagnostics_count(nint config);
    [DllImport(Lib)] public static extern Diagnostic ghostty_config_get_diagnostic(nint config, uint index);
    [DllImport(Lib)] public static extern byte ghostty_config_get(nint config, void* result, byte* key, nuint keyLen);
    [DllImport(Lib)] public static extern nint ghostty_config_clone(nint config);
    [DllImport(Lib)] public static extern Trigger ghostty_config_trigger(nint config, byte* action, nuint len);

    /// <summary>The shortcut bound to an action, like "Ctrl+Shift+T", or null.</summary>
    public static string? ShortcutFor(nint config, string action)
    {
        if (config == 0) return null;
        var b = System.Text.Encoding.UTF8.GetBytes(action);
        fixed (byte* p = b) return ghostty_config_trigger(config, p, (nuint)b.Length).ToString();
    }
    [DllImport(Lib)] public static extern GhosttyString ghostty_config_open_path();
    [DllImport(Lib)] public static extern void ghostty_string_free(GhosttyString s);
    [DllImport(Lib)] public static extern void ghostty_app_update_config(nint app, nint config);
    [DllImport(Lib)] public static extern byte ghostty_app_key(nint app, InputKey key);
    [DllImport(Lib)] public static extern byte ghostty_app_has_global_keybinds(nint app);
    [DllImport(Lib)] public static extern void ghostty_surface_update_config(nint surface, nint config);
    [DllImport(Lib)] public static extern byte ghostty_surface_binding_action(nint surface, byte* action, nuint len);

    /// <summary>Run a keybinding action (e.g. "set_surface_title:foo") on a surface.</summary>
    public static bool BindingAction(nint surface, string action)
    {
        if (surface == 0) return false;
        var b = System.Text.Encoding.UTF8.GetBytes(action);
        fixed (byte* p = b) return ghostty_surface_binding_action(surface, p, (nuint)b.Length) != 0;
    }

    /// <summary>Read a config value of a blittable type; false if unset or unknown.</summary>
    public static bool ConfigGet<T>(nint config, string key, out T value) where T : unmanaged
    {
        value = default;
        if (config == 0) return false;
        var k = System.Text.Encoding.UTF8.GetBytes(key);
        fixed (byte* kp = k)
        fixed (T* vp = &value)
            return ghostty_config_get(config, vp, kp, (nuint)k.Length) != 0;
    }

    [DllImport(Lib)] public static extern nint ghostty_app_new(RuntimeConfig* runtime, nint config);
    [DllImport(Lib)] public static extern void ghostty_app_free(nint app);
    [DllImport(Lib)] public static extern void ghostty_app_tick(nint app);
    [DllImport(Lib)] public static extern void ghostty_app_set_focus(nint app, byte focused);
    [DllImport(Lib)] public static extern byte ghostty_app_needs_confirm_quit(nint app);

    [DllImport(Lib)] public static extern SurfaceConfig ghostty_surface_config_new();
    [DllImport(Lib)] public static extern nint ghostty_surface_new(nint app, SurfaceConfig* config);
    [DllImport(Lib)] public static extern void ghostty_surface_free(nint surface);
    [DllImport(Lib)] public static extern void* ghostty_surface_userdata(nint surface);
    [DllImport(Lib)] public static extern SurfaceConfig ghostty_surface_inherited_config(nint surface, SurfaceContext context);
    [DllImport(Lib)] public static extern byte ghostty_surface_needs_confirm_quit(nint surface);
    [DllImport(Lib)] public static extern byte ghostty_surface_process_exited(nint surface);
    [DllImport(Lib)] public static extern byte ghostty_surface_key_is_binding(nint surface, InputKey key, nint flags);

    // Terminal inspector
    [DllImport(Lib)] public static extern nint ghostty_surface_inspector(nint surface);
    [DllImport(Lib)] public static extern void ghostty_inspector_free(nint surface);
    [DllImport(Lib)] public static extern void ghostty_inspector_set_focus(nint inspector, byte focused);
    [DllImport(Lib)] public static extern void ghostty_inspector_set_content_scale(nint inspector, double x, double y);
    [DllImport(Lib)] public static extern void ghostty_inspector_set_size(nint inspector, uint width, uint height);
    [DllImport(Lib)] public static extern void ghostty_inspector_mouse_button(nint inspector, MouseState state, MouseButton button, Mods mods);
    [DllImport(Lib)] public static extern void ghostty_inspector_mouse_pos(nint inspector, double x, double y);
    [DllImport(Lib)] public static extern void ghostty_inspector_mouse_scroll(nint inspector, double x, double y, int scrollMods);
    [DllImport(Lib)] public static extern void ghostty_inspector_key(nint inspector, InputAction action, int key, Mods mods);
    [DllImport(Lib)] public static extern void ghostty_inspector_text(nint inspector, byte* text);
    [DllImport(Lib)] public static extern nint ghostty_inspector_d3d11_init(nint inspector);
    [DllImport(Lib)] public static extern void ghostty_inspector_d3d11_render(nint inspector);
    [DllImport(Lib)] public static extern void ghostty_inspector_d3d11_shutdown(nint inspector);
    [DllImport(Lib)] public static extern void ghostty_surface_request_close(nint surface);
    [DllImport(Lib)] public static extern void ghostty_surface_set_size(nint surface, uint width, uint height);
    [DllImport(Lib)] public static extern void ghostty_surface_set_content_scale(nint surface, double x, double y);
    [DllImport(Lib)] public static extern void ghostty_surface_set_focus(nint surface, byte focused);
    [DllImport(Lib)] public static extern void ghostty_surface_set_occlusion(nint surface, byte visible);
    [DllImport(Lib)] public static extern SurfaceSize ghostty_surface_size(nint surface);
    [DllImport(Lib)] public static extern byte ghostty_surface_key(nint surface, InputKey key);
    [DllImport(Lib)] public static extern void ghostty_surface_text(nint surface, byte* text, nuint len);
    /// <summary>The Direct3D renderer's swap chain (IDXGISwapChain1*), or 0 for renderers that hand over frames instead.</summary>
    [DllImport(Lib)] public static extern nint ghostty_surface_swap_chain(nint surface);
    /// <summary>Paste text, with paste protection. The text must be null-terminated.</summary>
    [DllImport(Lib)] public static extern void ghostty_surface_paste_text(nint surface, byte* text, nuint len);
    [DllImport(Lib)] public static extern void ghostty_surface_ime_point(nint surface, double* x, double* y, double* width, double* height);
    [DllImport(Lib)] public static extern byte ghostty_surface_mouse_button(nint surface, MouseState state, MouseButton button, Mods mods);
    [DllImport(Lib)] public static extern byte ghostty_surface_has_selection(nint surface);
    [DllImport(Lib)] public static extern void ghostty_surface_preedit(nint surface, byte* text, nuint len);

    /// <summary>Show (or with null, clear) composing text at the cursor.</summary>
    public static void Preedit(nint surface, string? text)
    {
        if (surface == 0) return;
        if (string.IsNullOrEmpty(text))
        {
            ghostty_surface_preedit(surface, null, 0);
            return;
        }
        var b = System.Text.Encoding.UTF8.GetBytes(text);
        fixed (byte* p = b) ghostty_surface_preedit(surface, p, (nuint)b.Length);
    }
    [DllImport(Lib)] public static extern void ghostty_surface_mouse_pos(nint surface, double x, double y, Mods mods);
    [DllImport(Lib)] public static extern void ghostty_surface_mouse_scroll(nint surface, double x, double y, int scrollMods);
    [DllImport(Lib)] public static extern byte ghostty_surface_take_frame(nint surface, SurfaceFrame* frame);
    [DllImport(Lib)] public static extern void ghostty_surface_frame_free(SurfaceFrame* frame);
    [DllImport(Lib)] public static extern void ghostty_surface_complete_clipboard_request(nint surface, ClipboardComplete* complete, void* state);
    [DllImport(Lib)] public static extern void ghostty_surface_deny_clipboard_request(nint surface, void* state);

    /// <summary>Read a NUL-terminated UTF-8 string from libghostty.</summary>
    /// <summary>A string (or enum) config value.</summary>
    public static string? ConfigGetString(nint config, string key) =>
        ConfigGet(config, key, out nint p) && p != 0 ? Utf8((byte*)p) : null;

    public static string? Utf8(byte* s) =>
        s == null ? null : Marshal.PtrToStringUTF8((nint)s);
}
