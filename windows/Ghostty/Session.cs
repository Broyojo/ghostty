// Saving and restoring windows, tabs and splits (window-save-state), like
// the macOS app's window restoration. Each terminal comes back in its last
// working directory, which needs shell integration to be known.
//
//   * `always`: save when Ghostty quits, restore when it starts.
//   * `default`: like macOS, only when the system asks. Windows can restart
//     apps after an update or a restart ("Automatically save my restartable
//     apps", in Sign-in options); we register for that, save when the
//     session ends, and restore when Windows starts us again.
//   * `never`: neither.
//
// The state is a small JSON file next to the config. Only the first Ghostty
// process restores it, so starting a second one doesn't duplicate windows.
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using Ghostty.Interop;
using Microsoft.UI.Windowing;
using Windows.Graphics;

namespace Ghostty;

internal sealed class SessionFile
{
    public int Version { get; set; } = 1;
    public List<WindowState> Windows { get; set; } = [];
}

internal sealed class WindowState
{
    public int X { get; set; }
    public int Y { get; set; }
    public int Width { get; set; }
    public int Height { get; set; }
    public bool Maximized { get; set; }
    public int SelectedTab { get; set; }
    public List<TabState> Tabs { get; set; } = [];
}

internal sealed class TabState
{
    public NodeState Root { get; set; } = new();

    /// <summary>Which terminal had focus, in left-to-right, top-to-bottom order.</summary>
    public int Focused { get; set; }
}

/// <summary>A split tree node: a terminal (Pwd, Command) or a split (Horizontal, Ratio, First, Second).</summary>
internal sealed class NodeState
{
    public string? Pwd { get; set; }

    /// <summary>The shell, if not the configured command (from the shell menu).</summary>
    public string? Command { get; set; }
    public bool? Horizontal { get; set; }
    public double Ratio { get; set; } = 0.5;
    public NodeState? First { get; set; }
    public NodeState? Second { get; set; }
}

[JsonSourceGenerationOptions(WriteIndented = true, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(SessionFile))]
internal sealed partial class SessionJson : JsonSerializerContext;

internal static unsafe class Session
{
    /// <summary>The command-line argument Windows passes back when it restarts us.</summary>
    public const string RestoreArgument = "--restore-session";

    private static string FilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "ghostty", "window-state.json");

    private static string Mode =>
        Native.ConfigGetString(GhosttyRuntime.Config, "window-save-state") ?? "default";

    // Held for the life of the process: whoever created it first restores.
    private static Mutex? _firstInstance;
    private static bool _savedForSessionEnd;

    // -----------------------------------------------------------------------
    // Startup

    /// <summary>
    /// Restore the saved windows if this launch should. Returns false if
    /// there was nothing to restore, so the caller opens a new window.
    /// </summary>
    public static bool RestoreAtStartup(string[] args)
    {
        _firstInstance = new Mutex(true, "Local\\Ghostty.Windows.Session", out bool first);
        string mode = Mode;

        if (mode != "never") RegisterRestart();

        // Windows (after a reboot or update) and our own updater restart us
        // with RestoreArgument.
        bool restarted = args.Contains(RestoreArgument);
        bool wanted = mode == "always" || (mode == "default" && restarted);
        if (!wanted || !first) return false;

        SessionFile? file = Load();
        // A session saved for the system is used once.
        if (mode == "default") Delete();
        if (file == null || file.Windows.Count == 0) return false;

        int restored = 0;
        foreach (var state in file.Windows)
        {
            try
            {
                if (RestoreWindow(state)) restored++;
            }
            catch (Exception e)
            {
                Log.Warn($"couldn't restore a window: {e.Message}");
            }
        }
        Log.Info($"restored {restored} window(s)");
        return restored > 0;
    }

    private static SessionFile? Load()
    {
        try
        {
            if (!File.Exists(FilePath)) return null;
            return JsonSerializer.Deserialize(File.ReadAllText(FilePath), SessionJson.Default.SessionFile);
        }
        catch (Exception e)
        {
            Log.Warn($"couldn't read {FilePath}: {e.Message}");
            return null;
        }
    }

    private static bool RestoreWindow(WindowState state)
    {
        if (state.Tabs.Count == 0) return false;

        var window = GhosttyRuntime.NewWindow(tabs: false);

        // The saved place, unless it's no longer on any screen.
        var rect = new RectInt32(state.X, state.Y, state.Width, state.Height);
        if (state.Width > 0 && state.Height > 0 &&
            DisplayArea.GetFromRect(rect, DisplayAreaFallback.None) != null)
        {
            window.AppWindow.MoveAndResize(rect);
        }
        if (state.Maximized && window.AppWindow.Presenter is OverlappedPresenter p) p.Maximize();

        foreach (var tab in state.Tabs)
        {
            var leaves = new List<TerminalView>();
            var leftmost = Leftmost(tab.Root);
            var first = window.RestoredView(window.Panels.Any() ? SurfaceContext.Tab : SurfaceContext.Window, ExistingDirectory(leftmost.Pwd), leftmost.Command);
            leaves.Add(first);
            var panel = window.AddTab(first);
            Build(window, panel, tab.Root, first, leaves);
            var focus = leaves.ElementAtOrDefault(tab.Focused);
            if (focus != null) panel.SetFocused(focus);
        }
        window.SelectedTabIndex = Math.Clamp(state.SelectedTab, 0, state.Tabs.Count - 1);
        return true;
    }

    private static NodeState Leftmost(NodeState node) => node.First != null ? Leftmost(node.First) : node;

    /// <summary>A saved directory, if it still exists; otherwise the default.</summary>
    private static string? ExistingDirectory(string? path) =>
        path != null && Directory.Exists(path) ? path : null;

    /// <summary>
    /// Recreate a saved tree under the terminal for its leftmost leaf: split
    /// it to add the second subtree's leftmost leaf, then build each side.
    /// Collects the terminals in order (for restoring focus).
    /// </summary>
    private static void Build(MainWindow window, SplitPanel panel, NodeState node, TerminalView leftmost, List<TerminalView> leaves)
    {
        if (node.First == null || node.Second == null) return;

        var secondLeaf = Leftmost(node.Second);
        var second = window.RestoredView(SurfaceContext.Split, ExistingDirectory(secondLeaf.Pwd), secondLeaf.Command);
        bool horizontal = node.Horizontal ?? true;
        var branch = panel.Split(leftmost, second, horizontal ? SplitDirection.Right : SplitDirection.Down);
        if (branch != null) branch.Ratio = Math.Clamp(node.Ratio, 0.1, 0.9);

        // Leaves in order: the first subtree's, then the second's.
        int at = leaves.IndexOf(leftmost);
        var firstLeaves = new List<TerminalView> { leftmost };
        Build(window, panel, node.First, leftmost, firstLeaves);
        var secondLeaves = new List<TerminalView> { second };
        Build(window, panel, node.Second, second, secondLeaves);
        leaves.RemoveAt(at);
        leaves.InsertRange(at, firstLeaves.Concat(secondLeaves));
    }

    // -----------------------------------------------------------------------
    // Saving

    /// <summary>Ghostty is quitting (all windows at once, or the last one closing).</summary>
    public static void SaveOnQuit(IEnumerable<MainWindow> windows)
    {
        if (_savedForSessionEnd) return;
        if (Mode == "always") Save(windows);
    }

    /// <summary>Ghostty is restarting itself (to update): save so it comes back as it was.</summary>
    public static void SaveForRestart(IEnumerable<MainWindow> windows)
    {
        if (Mode == "never") return;
        Save(windows);
        _savedForSessionEnd = true;
    }

    private static void Save(IEnumerable<MainWindow> windows)
    {
        var file = new SessionFile();
        foreach (var window in windows)
        {
            if (window.IsQuick) continue;
            var state = Capture(window);
            if (state.Tabs.Count > 0) file.Windows.Add(state);
        }

        try
        {
            if (file.Windows.Count == 0)
            {
                Delete();
                return;
            }
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            string tmp = FilePath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(file, SessionJson.Default.SessionFile));
            File.Move(tmp, FilePath, overwrite: true);
        }
        catch (Exception e)
        {
            Log.Warn($"couldn't save the session: {e.Message}");
        }
    }

    private static void Delete()
    {
        try { File.Delete(FilePath); } catch { }
    }

    private static WindowState Capture(MainWindow window)
    {
        var app = window.AppWindow;
        bool maximized = app.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Maximized };
        var state = new WindowState
        {
            Maximized = maximized,
            SelectedTab = Math.Max(0, window.SelectedTabIndex),
        };

        // The normal (restored) bounds even when maximized, so restoring
        // and then un-maximizing lands in the right place.
        var placement = new WINDOWPLACEMENT { length = sizeof(WINDOWPLACEMENT) };
        if (maximized && GetWindowPlacement(window.Hwnd, &placement) != 0)
        {
            var r = placement.rcNormalPosition;
            (state.X, state.Y, state.Width, state.Height) = (r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top);
        }
        else
        {
            (state.X, state.Y, state.Width, state.Height) = (app.Position.X, app.Position.Y, app.Size.Width, app.Size.Height);
        }

        foreach (var panel in window.Panels)
        {
            if (panel.Root == null) continue;
            var views = panel.Views.ToList();
            state.Tabs.Add(new TabState
            {
                Root = Capture(panel.Root),
                Focused = panel.Focused != null ? Math.Max(0, views.IndexOf(panel.Focused)) : 0,
            });
        }
        return state;
    }

    private static NodeState Capture(SplitNode node) => node switch
    {
        SplitBranch b => new NodeState
        {
            Horizontal = b.Horizontal,
            Ratio = b.Ratio,
            First = Capture(b.First),
            Second = Capture(b.Second),
        },
        SplitLeaf l => new NodeState { Pwd = l.View.Pwd, Command = l.View.Command },
        _ => new NodeState(),
    };

    // -----------------------------------------------------------------------
    // The system: restart registration and session end

    private const uint RESTART_NO_CRASH = 1, RESTART_NO_HANG = 2;

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern int RegisterApplicationRestart(string commandLine, uint flags);

    /// <summary>Ask Windows to start us again (with RestoreArgument) after an update or restart, not after a crash.</summary>
    private static void RegisterRestart()
    {
        int hr = RegisterApplicationRestart(RestoreArgument, RESTART_NO_CRASH | RESTART_NO_HANG);
        if (hr < 0) Log.Warn($"RegisterApplicationRestart failed (hr=0x{hr:x8})");
    }

    private const uint WM_QUERYENDSESSION = 0x0011, WM_ENDSESSION = 0x0016;

    [DllImport("comctl32.dll")]
    private static extern int SetWindowSubclass(nint hwnd, delegate* unmanaged<nint, uint, nint, nint, nuint, nuint, nint> proc, nuint id, nuint data);

    [DllImport("comctl32.dll")]
    private static extern nint DefSubclassProc(nint hwnd, uint msg, nint wParam, nint lParam);

    /// <summary>Watch a window for the session ending, to save before Windows closes us.</summary>
    public static void Attach(MainWindow window)
    {
        if (window.IsQuick) return;
        SetWindowSubclass(window.Hwnd, &SubclassProc, 1, 0);
    }

    [UnmanagedCallersOnly]
    private static nint SubclassProc(nint hwnd, uint msg, nint wParam, nint lParam, nuint id, nuint data)
    {
        if (msg is WM_QUERYENDSESSION or WM_ENDSESSION && !_savedForSessionEnd)
        {
            try
            {
                if (Mode != "never")
                {
                    Save(GhosttyRuntime.Windows);
                    Log.Info("saved the session for the system");
                }
                _savedForSessionEnd = true;
            }
            catch (Exception e)
            {
                Log.Warn($"couldn't save the session: {e.Message}");
            }
            // Don't hold up the shutdown.
            if (msg == WM_QUERYENDSESSION) return 1;
        }
        return DefSubclassProc(hwnd, msg, wParam, lParam);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WINDOWPLACEMENT
    {
        public int length, flags, showCmd;
        public Win32.POINT ptMinPosition, ptMaxPosition;
        public Win32.RECT rcNormalPosition;
    }

    [DllImport("user32.dll")]
    private static extern int GetWindowPlacement(nint hwnd, WINDOWPLACEMENT* placement);
}
