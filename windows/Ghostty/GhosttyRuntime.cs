// The libghostty app: one per process. Owns the ghostty_app_t, ticks it on
// the UI thread when libghostty wakes us, and routes actions and clipboard
// requests to the right window or terminal.
using System.Runtime.InteropServices;
using System.Text;
using Ghostty.Interop;
using Microsoft.UI.Dispatching;

namespace Ghostty;

internal static unsafe partial class GhosttyRuntime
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

        Log.Startup("ui thread");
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
        GlobalKeys.Update();
        Log.Startup("libghostty ready");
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

    /// <param name="tabs">False for an empty window, for the caller to fill (restoring a session).</param>
    public static MainWindow NewWindow(nint inheritFrom = 0, bool tabs = true)
    {
        var window = new MainWindow();
        Windows.Add(window);
        Session.Attach(window);
        window.Closed += (_, _) =>
        {
            Windows.Remove(window);
            if (Windows.Count == 0) Quit();
        };
        if (tabs) window.AddTab(inheritFrom);
        window.Activate();
        return window;
    }

    private static bool _quitting;

    /// <summary>A window is closing for good. If it's the last, Ghostty is quitting: save the session.</summary>
    public static void WindowClosing(MainWindow window)
    {
        if (_quitting || window.IsQuick) return;
        if (Windows.Count == 1 && ReferenceEquals(Windows[0], window)) Session.SaveOnQuit(Windows);
    }



    public static void Dispatch(Action action) => _dispatcher?.TryEnqueue(() => action());

    /// <summary>Bring the most recently used window to the front.</summary>
    public static void ActivateLastWindow()
    {
        var w = Windows.LastOrDefault();
        w?.Activate();
    }

    /// <summary>Re-read the config files and apply them (reload_config).</summary>
    private static void ReloadConfig(TerminalView? view, bool soft)
    {
        if (App == 0) return;
        if (soft)
        {
            if (view != null) Native.ghostty_surface_update_config(view.Surface, Config);
            else Native.ghostty_app_update_config(App, Config);
            return;
        }

        // The applied config comes back through config_change; we don't own
        // this one past the call.
        nint fresh = LoadConfig();
        if (view != null) Native.ghostty_surface_update_config(view.Surface, fresh);
        else Native.ghostty_app_update_config(App, fresh);
        Native.ghostty_config_free(fresh);
    }

    /// <summary>The app's config changed (a reload, or a theme switch): adopt it.</summary>
    private static void ConfigChanged(nint config)
    {
        nint clone = Native.ghostty_config_clone(config);
        if (clone == 0) return;
        nint old = Config;
        Config = clone;
        Style = AppStyle.FromConfig(Config);
        foreach (var w in Windows) w.ApplyStyle();
        if (old != 0) Native.ghostty_config_free(old);
        GlobalKeys.Update();
    }

    private static void OpenConfig()
    {
        var str = Native.ghostty_config_open_path();
        string path = str.ToString();
        Native.ghostty_string_free(str);
        if (path.Length == 0) return;
        // config.ghostty usually has no associated app; fall back to Notepad.
        if (!Win32.ShellOpen(path)) Win32.ShellOpen("notepad.exe", $"\"{path}\"");
    }

    private static bool GotoWindow(MainWindow? from, int delta)
    {
        if (Windows.Count < 2 || from == null) return false;
        int i = Windows.IndexOf(from);
        Windows[(i + delta + Windows.Count) % Windows.Count].Activate();
        return true;
    }

    private static bool _hidden;

    /// <summary>toggle_visibility: hide all windows, or bring them back.</summary>
    private static void ToggleVisibility()
    {
        _hidden = !_hidden;
        foreach (var w in Windows)
        {
            if (_hidden) w.AppWindow.Hide();
            else w.AppWindow.Show();
        }
        if (!_hidden) ActivateLastWindow();
    }

    public static void Quit()
    {
        _quitting = true;
        Undo.DiscardAll();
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
                window?.RequestClose();
                return window != null;

            case ActionTag.CloseAllWindows:
            case ActionTag.Quit:
                RequestQuit(window);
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

            case ActionTag.ReloadConfig:
                ReloadConfig(view, action.Byte8 != 0);
                return true;

            case ActionTag.ConfigChange:
                // Surface-level changes are conditional config; the app-level
                // one is what we draw with.
                if (view == null) ConfigChanged(action.Nint8);
                return true;

            case ActionTag.OpenConfig:
                OpenConfig();
                return true;

            case ActionTag.StartSearch:
                view?.StartSearch(Native.Utf8(action.Ptr0) ?? "");
                return view != null;

            case ActionTag.EndSearch:
                view?.EndSearch();
                return view != null;

            case ActionTag.SearchTotal:
                view?.SetSearchTotal(action.Nint8);
                return view != null;

            case ActionTag.SearchSelected:
                view?.SetSearchSelected(action.Nint8);
                return view != null;

            case ActionTag.ToggleQuickTerminal:
                QuickTerminal.Toggle();
                return true;

            case ActionTag.ToggleCommandPalette:
                if (view?.Window == null) return false;
                view.Window.ToggleCommandPalette(view);
                return true;

            case ActionTag.MoveTab:
                if (view == null || window == null) return false;
                window.MoveTab(view, (int)action.Nint8);
                return true;

            case ActionTag.GotoWindow:
                return GotoWindow(window, action.Int0 == 0 ? -1 : 1);

            case ActionTag.ToggleVisibility:
                ToggleVisibility();
                return true;

            case ActionTag.PromptTitle:
                if (view?.Window == null) return false;
                _ = view.Window.PromptTitleAsync(view, (PromptTitle)action.Int0);
                return true;

            case ActionTag.CopyTitleToClipboard:
                if (view?.Window == null) return false;
                return Win32.SetClipboardText(view.Window.Hwnd, view.Title);

            case ActionTag.MouseOverLink:
                view?.SetHoveredLink(action.Size16 == 0 ? null
                    : Encoding.UTF8.GetString(action.Ptr0, (int)action.Size16));
                return view != null;

            case ActionTag.ProgressReport:
                if (view?.Window == null) return false;
                view.Window.SetProgress(view, (ProgressState)action.Int0, action.SByte12);
                return true;

            case ActionTag.DesktopNotification:
                Notifications.Show(Native.Utf8(action.Ptr0) ?? "", Native.Utf8(action.Ptr1) ?? "");
                return true;

            case ActionTag.RingBell:
                view?.Window?.RingBell(view);
                return true;

            case ActionTag.ShowChildExited:
                // Leave the surface open so the "process exited" message shows.
                return false;

            case ActionTag.Undo:
                return Undo.UndoLast();

            case ActionTag.Redo:
                return Undo.RedoLast();

            case ActionTag.CheckForUpdates:
                _ = Updater.CheckAsync(manual: true);
                return true;

            case ActionTag.Pwd:
                if (view != null) view.Pwd = Native.Utf8(action.Ptr0);
                return view != null;

            case ActionTag.Inspector:
                // ghostty_action_inspector_e: toggle, show, hide.
                if (view == null) return false;
                view.SetInspectorVisible(action.Int0 switch
                {
                    1 => true,
                    2 => false,
                    _ => !view.InspectorVisible,
                });
                return true;

            case ActionTag.RenderInspector:
                // The inspector redraws on its own timer while shown.
                return true;

            case ActionTag.Scrollbar:
                // ghostty_action_scrollbar_s: total, offset, len (u64s).
                view?.SetScrollbar((ulong)action.Nint8, (ulong)action.Size16, (ulong)action.Size2);
                return view != null;

            case ActionTag.RendererHealth:
                view?.RendererHealthChanged();
                return view != null;

            case ActionTag.QuitTimer:
            case ActionTag.CellSize:
            case ActionTag.ColorChange:
            case ActionTag.SizeLimit:
            case ActionTag.InitialSize:
            case ActionTag.KeySequence:
            case ActionTag.KeyTable:
            case ActionTag.SelectionChanged:
            case ActionTag.CommandFinished:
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
        bool confirm = processAlive != 0;
        _dispatcher?.TryEnqueue(() => view.Window?.RequestCloseSurface(view, confirm));
    }
}

/// <summary>Config-driven styling for what the app draws (split dimming, dividers).</summary>
internal sealed record AppStyle(
    double UnfocusedSplitOpacity,
    global::Windows.UI.Color UnfocusedSplitFill,
    global::Windows.UI.Color DividerColor,
    Microsoft.UI.Xaml.ElementTheme Theme)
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

        // window-theme: auto (the default) follows the terminal background,
        // since our tabs share the title bar with it.
        string windowTheme = "auto";
        unsafe
        {
            if (Native.ConfigGet(config, "window-theme", out nint p) && p != 0)
                windowTheme = Native.Utf8((byte*)p) ?? "auto";
        }
        double lum = (0.299 * bg.R + 0.587 * bg.G + 0.114 * bg.B) / 255;
        var theme = windowTheme switch
        {
            "light" => Microsoft.UI.Xaml.ElementTheme.Light,
            "dark" => Microsoft.UI.Xaml.ElementTheme.Dark,
            "system" => Microsoft.UI.Xaml.ElementTheme.Default,
            _ => lum > 0.5 ? Microsoft.UI.Xaml.ElementTheme.Light : Microsoft.UI.Xaml.ElementTheme.Dark,
        };

        return new AppStyle(opacity, fill.ToColor(), divider.ToColor(), theme);
    }
}
