// The libghostty app: one per process. Owns the ghostty_app_t, ticks it on
// the UI thread when libghostty wakes us, and routes actions and clipboard
// requests to the right window or terminal.
using System.Runtime.InteropServices;
using System.Text;
using Ghostty.Interop;
using Microsoft.UI.Dispatching;

namespace Ghostty;

internal static unsafe class GhosttyRuntime
{
    public static nint App { get; private set; }
    public static nint Config { get; private set; }

    private static DispatcherQueue? _dispatcher;
    private static int _tickQueued;

    public static readonly List<MainWindow> Windows = new();

    /// <summary>Colors and such from the config that the app draws itself.</summary>
    public static AppStyle Style { get; private set; } = AppStyle.FromConfig(0);

    /// <summary>Initialize libghostty and create the app. Call once on the UI thread.</summary>
    public static void Initialize(DispatcherQueue dispatcher)
    {
        Native.AssertLayout();
        _dispatcher = dispatcher;

        // On Windows, libghostty reads the process command line itself.
        if (Native.ghostty_init(0, null) != 0)
            throw new InvalidOperationException("ghostty_init failed");

        Config = LoadConfig();
        Style = AppStyle.FromConfig(Config);

        var rt = new RuntimeConfig
        {
            Userdata = null,
            SupportsSelectionClipboard = 0,
            WakeupCb = &OnWakeup,
            ActionCb = &OnAction,
            ReadClipboardCb = &OnReadClipboard,
            ConfirmReadClipboardCb = &OnConfirmReadClipboard,
            WriteClipboardCb = &OnWriteClipboard,
            CloseSurfaceCb = &OnCloseSurface,
        };
        App = Native.ghostty_app_new(&rt, Config);
        if (App == 0) throw new InvalidOperationException("ghostty_app_new failed");
    }

    private static nint LoadConfig()
    {
        nint config = Native.ghostty_config_new();
        Native.ghostty_config_load_default_files(config);
        Native.ghostty_config_load_recursive_files(config);
        Native.ghostty_config_finalize(config);

        uint n = Native.ghostty_config_diagnostics_count(config);
        for (uint i = 0; i < n; i++)
        {
            var d = Native.ghostty_config_get_diagnostic(config, i);
            Log.Error($"config: {Native.Utf8(d.Message)}");
        }
        return config;
    }

    public static void Tick()
    {
        Interlocked.Exchange(ref _tickQueued, 0);
        if (App != 0) Native.ghostty_app_tick(App);
    }

    // -----------------------------------------------------------------------
    // Windows

    public static MainWindow NewWindow(nint inheritFrom = 0)
    {
        var window = new MainWindow();
        Windows.Add(window);
        window.Closed += (_, _) =>
        {
            Windows.Remove(window);
            if (Windows.Count == 0) Quit();
        };
        window.AddTab(inheritFrom);
        window.Activate();
        return window;
    }

    public static void Quit()
    {
        foreach (var w in Windows.ToArray()) w.CloseAllTabs();
        if (App != 0)
        {
            Native.ghostty_app_free(App);
            App = 0;
        }
        Microsoft.UI.Xaml.Application.Current.Exit();
    }

    // -----------------------------------------------------------------------
    // Callbacks from libghostty

    [UnmanagedCallersOnly]
    private static void OnWakeup(void* userdata)
    {
        // Called from any thread. Coalesce into one tick on the UI thread.
        if (Interlocked.Exchange(ref _tickQueued, 1) == 0)
            _dispatcher?.TryEnqueue(Tick);
    }

    [UnmanagedCallersOnly]
    private static byte OnAction(nint app, Target target, GhosttyAction action)
    {
        try
        {
            TerminalView? view = target.Tag == TargetTag.Surface ? TerminalView.FromSurface(target.Surface) : null;
            if (_dispatcher is { HasThreadAccess: false })
            {
                // Actions normally arrive during ghostty_app_tick on the UI
                // thread. If one doesn't, handle it there asynchronously.
                var a = action;
                _dispatcher.TryEnqueue(() => HandleAction(view, a));
                return 1;
            }
            return HandleAction(view, action) ? (byte)1 : (byte)0;
        }
        catch (Exception e)
        {
            Log.Error($"action {action.Tag} failed: {e}");
            return 0;
        }
    }

    private static bool HandleAction(TerminalView? view, GhosttyAction action)
    {
        var window = view?.Window ?? Windows.FirstOrDefault();
        switch (action.Tag)
        {
            case ActionTag.Render:
                view?.PresentLatestFrame();
                return view != null;

            case ActionTag.NewWindow:
                NewWindow(view?.Surface ?? 0);
                return true;

            case ActionTag.NewTab:
                if (window == null) NewWindow(view?.Surface ?? 0);
                else window.AddTab(view?.Surface ?? 0);
                return true;

            case ActionTag.CloseTab:
                if (view == null || window == null) return false;
                window.CloseTabs(view, (CloseTabMode)action.Int0);
                return true;

            case ActionTag.CloseWindow:
                window?.Close();
                return window != null;

            case ActionTag.CloseAllWindows:
            case ActionTag.Quit:
                Quit();
                return true;

            case ActionTag.NewSplit:
                if (view?.Window == null) return false;
                view.Window.NewSplit(view, (SplitDirection)action.Int0);
                return true;

            case ActionTag.GotoSplit:
                return view?.Panel?.GotoSplit(view, (GotoSplit)action.Int0) ?? false;

            case ActionTag.ResizeSplit:
                if (view?.Panel == null) return false;
                view.Panel.ResizeSplit(view, (ResizeSplitDirection)action.Int12, action.U16At8);
                return true;

            case ActionTag.EqualizeSplits:
                if (view?.Panel == null) return false;
                view.Panel.Equalize();
                return true;

            case ActionTag.ToggleSplitZoom:
                if (view?.Panel == null) return false;
                view.Panel.ToggleZoom(view);
                return true;

            case ActionTag.GotoTab:
                if (window == null) return false;
                window.GotoTab(action.Int0);
                return true;

            case ActionTag.ToggleFullscreen:
                window?.ToggleFullscreen();
                return window != null;

            case ActionTag.ToggleMaximize:
                window?.ToggleMaximize();
                return window != null;

            case ActionTag.SetTitle:
            case ActionTag.SetTabTitle:
                if (view == null) return false;
                view.SetTitle(Native.Utf8(action.Ptr0) ?? "");
                return true;

            case ActionTag.MouseShape:
                view?.SetMouseShape((MouseShape)action.Int0);
                return view != null;

            case ActionTag.MouseVisibility:
                view?.SetMouseVisible(action.Int0 == 0);
                return view != null;

            case ActionTag.OpenUrl:
            {
                var url = Encoding.UTF8.GetString(action.Ptr1, (int)action.Size2);
                if (Uri.TryCreate(url, UriKind.Absolute, out var uri))
                    _ = global::Windows.System.Launcher.LaunchUriAsync(uri);
                return true;
            }

            case ActionTag.RingBell:
                // A real bell (sound/flash) is a later addition.
                return true;

            case ActionTag.ShowChildExited:
                // Leave the surface open so the "process exited" message shows.
                return false;

            case ActionTag.QuitTimer:
            case ActionTag.CellSize:
            case ActionTag.RendererHealth:
            case ActionTag.ColorChange:
            case ActionTag.ConfigChange:
            case ActionTag.Pwd:
            case ActionTag.MouseOverLink:
            case ActionTag.SizeLimit:
            case ActionTag.InitialSize:
            case ActionTag.KeySequence:
            case ActionTag.KeyTable:
            case ActionTag.SelectionChanged:
            case ActionTag.Scrollbar:
            case ActionTag.CommandFinished:
            case ActionTag.ProgressReport:
                // Informational; nothing to do yet.
                return false;

            default:
                Log.Error($"unhandled action {action.Tag}");
                return false;
        }
    }

    [UnmanagedCallersOnly]
    private static ClipboardReadResult OnReadClipboard(
        void* userdata, ClipboardKind kind, void* state, byte** mimes, nuint mimesLen, byte list)
    {
        var view = TerminalView.FromUserdata(userdata);
        if (view == null || kind != ClipboardKind.Standard) return ClipboardReadResult.Unsupported;

        string? text = Win32.GetClipboardText(view.Window?.Hwnd ?? 0);

        if (text == null && list == 0) return ClipboardReadResult.Unavailable;

        CompleteClipboard(view.Surface, state, text, confirmed: false);
        return ClipboardReadResult.Started;
    }

    private static void CompleteClipboard(nint surface, void* state, string? text, bool confirmed)
    {
        byte[] mime = "text/plain\0"u8.ToArray();
        byte[] data = text == null ? Array.Empty<byte>() : Encoding.UTF8.GetBytes(text);
        fixed (byte* m = mime)
        fixed (byte* d = data)
        {
            var c = new ClipboardContent { Mime = m, Data = d, Len = (nuint)data.Length };
            byte* available = m;
            var complete = new ClipboardComplete
            {
                Contents = text == null ? null : &c,
                ContentsLen = text == null ? 0u : 1u,
                Available = &available,
                AvailableLen = text == null ? 0u : 1u,
                Confirmed = confirmed ? (byte)1 : (byte)0,
            };
            Native.ghostty_surface_complete_clipboard_request(surface, &complete, state);
        }
    }

    [UnmanagedCallersOnly]
    private static void OnConfirmReadClipboard(
        void* userdata, ClipboardConfirm* confirm, void* state, ClipboardRequest request)
    {
        var view = TerminalView.FromUserdata(userdata);
        if (view == null) return;

        // Copy the text now: the confirmation completes asynchronously.
        string? text = null;
        for (nuint i = 0; i < confirm->ContentsLen; i++)
        {
            var c = confirm->Contents[i];
            if (Native.Utf8(c.Mime) == "text/plain")
                text = Encoding.UTF8.GetString(c.Data, (int)c.Len);
        }

        _ = view.ConfirmClipboardAsync(request, text ?? "").ContinueWith(t =>
        {
            _dispatcher?.TryEnqueue(() =>
            {
                if (view.Surface == 0) return;
                if (t.Result) CompleteClipboard(view.Surface, state, text, confirmed: true);
                else Native.ghostty_surface_deny_clipboard_request(view.Surface, state);
            });
        });
    }

    [UnmanagedCallersOnly]
    private static void OnWriteClipboard(
        void* userdata, ClipboardKind kind, ClipboardContent* contents, nuint len, byte confirm)
    {
        if (kind != ClipboardKind.Standard || len == 0) return;
        for (nuint i = 0; i < len; i++)
        {
            if (Native.Utf8(contents[i].Mime) != "text/plain") continue;
            var text = Encoding.UTF8.GetString(contents[i].Data, (int)contents[i].Len);
            var owner = TerminalView.FromUserdata(userdata)?.Window?.Hwnd ?? 0;
            if (!Win32.SetClipboardText(owner, text))
                Log.Error("clipboard write failed");
            return;
        }
    }

    [UnmanagedCallersOnly]
    private static void OnCloseSurface(void* userdata, byte processAlive)
    {
        var view = TerminalView.FromUserdata(userdata);
        if (view == null) return;
        _dispatcher?.TryEnqueue(() => view.Window?.CloseSurface(view));
    }
}

/// <summary>Config-driven styling for what the app draws (split dimming, dividers).</summary>
internal sealed record AppStyle(double UnfocusedSplitOpacity, global::Windows.UI.Color UnfocusedSplitFill, global::Windows.UI.Color DividerColor)
{
    public static AppStyle FromConfig(nint config)
    {
        if (!Native.ConfigGet(config, "background", out ConfigColor bg)) bg = new ConfigColor { R = 0x28, G = 0x2c, B = 0x34 };
        if (!Native.ConfigGet(config, "unfocused-split-opacity", out double opacity)) opacity = 0.7;
        if (!Native.ConfigGet(config, "unfocused-split-fill", out ConfigColor fill)) fill = bg;

        // Like the macOS app: darken the background a little on light
        // themes and a lot on dark ones.
        if (!Native.ConfigGet(config, "split-divider-color", out ConfigColor divider))
        {
            double luminance = (0.299 * bg.R + 0.587 * bg.G + 0.114 * bg.B) / 255;
            double keep = luminance > 0.5 ? 0.92 : 0.6;
            divider = new ConfigColor { R = (byte)(bg.R * keep), G = (byte)(bg.G * keep), B = (byte)(bg.B * keep) };
        }

        return new AppStyle(opacity, fill.ToColor(), divider.ToColor());
    }
}
