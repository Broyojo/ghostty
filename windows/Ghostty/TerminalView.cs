// A terminal: one libghostty surface shown in a WinUI control.
//
// libghostty renders offscreen; on GHOSTTY_ACTION_RENDER we take the frame
// (premultiplied BGRA, top row first) and copy it into a WriteableBitmap
// sized in physical pixels, so text is drawn 1:1 at any display scale.
// Keyboard, text, pointer, focus, size and scale go back to the surface.
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using Ghostty.Interop;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.System;

namespace Ghostty;

internal sealed unsafe partial class TerminalView : UserControl, ITsfTarget
{
    public nint Surface { get; private set; }
    public MainWindow? Window { get; set; }
    public SplitPanel? Panel { get; set; }
    public string Title { get; private set; } = "Ghostty";

    /// <summary>The working directory the shell last reported (pwd action), if any.</summary>
    public string? Pwd { get; set; }

    /// <summary>Where to start the shell, for a restored terminal. Otherwise inherited or the default.</summary>
    public string? WorkingDirectory { get; init; }

    /// <summary>The shell to run instead of the configured command (the shell menu), if any.</summary>
    public string? Command { get; init; }

    /// <summary>
    /// Take focus once loaded (a new terminal). Restored terminals don't:
    /// only the one that had focus in its tab takes it back.
    /// </summary>
    public bool FocusOnLoad { get; init; } = true;

    /// <summary>The title to show: with a bell in front after an unseen bell (bell-features=title).</summary>
    public string DisplayTitle => _bell ? "\U0001F514 " + Title : Title;

    public event EventHandler? TitleChanged;
    private bool _bell;
    private bool _firstFrame;
    private static bool _anyFrame;

    // The URL under the mouse, shown in the bottom-left corner like a browser.
    private readonly TextBlock _linkText = new()
    {
        FontSize = 12,
        TextTrimming = TextTrimming.CharacterEllipsis,
        MaxLines = 1,
    };
    private readonly Border _link;
    private readonly SearchBar _search;
    private readonly TerminalScroller _scroller;

    private readonly Image _image = new()
    {
        Stretch = Stretch.Fill,
        HorizontalAlignment = HorizontalAlignment.Left,
        VerticalAlignment = VerticalAlignment.Top,
    };
    // Covers the terminal when it's an unfocused split (unfocused-split-opacity).
    private readonly Microsoft.UI.Xaml.Shapes.Rectangle _dim = new()
    {
        IsHitTestVisible = false,
        Visibility = Visibility.Collapsed,
    };
    private WriteableBitmap? _bitmap;
    // With the Direct3D renderer, frames go straight to this panel's swap
    // chain; the image above is only for renderers that hand over frames.
    private SwapChainPanel? _panel;
    private GCHandle _self;
    private readonly nint _inheritFrom;

    /// <summary>The terminal's area: all of us, or the top half with the inspector shown.</summary>
    private readonly Grid _area = new();
    private readonly Grid _outer = new();
    private InspectorView? _inspectorView;

    public bool InspectorVisible => _inspectorView != null;

    /// <summary>Show or hide the terminal inspector below the terminal, like the macOS app.</summary>
    public void SetInspectorVisible(bool visible)
    {
        if (visible == InspectorVisible || Surface == 0) return;
        if (visible)
        {
            _outer.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            _outer.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            var inspector = new InspectorView(this);
            Grid.SetRow(inspector, 1);
            _outer.Children.Add(inspector);
            _inspectorView = inspector;
            inspector.Loaded += (_, _) => inspector.Focus(FocusState.Programmatic);
        }
        else
        {
            var inspector = _inspectorView!;
            _inspectorView = null;
            inspector.Close();
            _outer.Children.Remove(inspector);
            _outer.RowDefinitions.Clear();
            Focus(FocusState.Programmatic);
        }
    }

    private bool IsInInspector(object? source)
    {
        for (var o = source as DependencyObject; o != null; o = VisualTreeHelper.GetParent(o))
        {
            if (ReferenceEquals(o, _inspectorView)) return true;
            if (ReferenceEquals(o, this)) return false;
        }
        return false;
    }
    private readonly SurfaceContext _context;
    private double _scale = 1.0;
    private char _pendingHighSurrogate;

    // Key text from characters (see OnKey): the key waiting for its
    // characters, and whether a dead key's accent is showing as preedit.
    private InputKey? _pendingKey;
    private string _pendingAccent = "";
    private bool _composing;

    /// <summary>The held key got no character: it was a dead key. Show its accent until the next key.</summary>
    private void FlushPendingAsDead()
    {
        if (_pendingKey is not { } key) return;
        _pendingKey = null;
        _composing = true;
        Native.Preedit(Surface, _pendingAccent);
        key.Composing = 1;
        Native.ghostty_surface_key(Surface, key);
    }

    private void EndComposing()
    {
        _composing = false;
        Native.Preedit(Surface, null);
    }

    /// <summary>
    /// Type text that has no key of its own (IME results, the leftover
    /// character of a dead key that didn't combine, injected Unicode
    /// input): a press of no particular key carrying the text, as the GTK
    /// app does. Not ghostty_surface_text, which pastes.
    /// </summary>
    private void SendText(string text)
    {
        if (Surface == 0 || text.Length == 0) return;
        var utf8 = System.Text.Encoding.UTF8.GetBytes(text + "\0");
        fixed (byte* p = utf8)
        {
            Native.ghostty_surface_key(Surface, new InputKey { Action = InputAction.Press, Text = p });
        }
    }

    // -----------------------------------------------------------------------
    // IME (see Interop/Tsf.cs)

    void ITsfTarget.SetPreedit(string text)
    {
        if (Surface != 0) Native.Preedit(Surface, text.Length > 0 ? text : null);
    }

    void ITsfTarget.CommitText(string text) => SendText(text);

    Win32.RECT ITsfTarget.CursorRect()
    {
        if (Surface == 0 || Window == null) return default;
        // libghostty gives the cursor in DIPs from our top-left: x is the
        // middle of the cell, y its bottom.
        double x, y, w, h;
        Native.ghostty_surface_ime_point(Surface, &x, &y, &w, &h);
        var origin = TransformToVisual(null).TransformPoint(default);
        return ScreenRect(origin.X + x, origin.Y + y - h, Math.Max(w, 1), h);
    }

    Win32.RECT ITsfTarget.ViewRect()
    {
        var origin = TransformToVisual(null).TransformPoint(default);
        return ScreenRect(origin.X, origin.Y, _area.ActualWidth, _area.ActualHeight);
    }

    /// <summary>A rectangle in DIPs from the window's content origin, in screen pixels.</summary>
    private Win32.RECT ScreenRect(double x, double y, double w, double h)
    {
        var p = new Win32.POINT();
        if (Window != null) Win32.ClientToScreen(Window.Hwnd, ref p);
        double s = _scale;
        return new Win32.RECT
        {
            Left = p.X + (int)Math.Round(x * s),
            Top = p.Y + (int)Math.Round(y * s),
            Right = p.X + (int)Math.Round((x + w) * s),
            Bottom = p.Y + (int)Math.Round((y + h) * s),
        };
    }

    /// <param name="inheritFrom">A surface whose config (cwd, font size) to inherit, or 0.</param>
    public TerminalView(nint inheritFrom, SurfaceContext context)
    {
        _inheritFrom = inheritFrom;
        _context = context;
        var root = _area;
        _outer.Children.Add(_area);
        root.Children.Add(_image);
        root.Children.Add(_dim);
        _scroller = new TerminalScroller(this);
        root.Children.Add(_scroller.Bar);
        _link = Themed.Chip();
        _link.Child = _linkText;
        _link.Padding = new Thickness(6, 2, 6, 2);
        _link.CornerRadius = new CornerRadius(0, 4, 0, 0);
        _link.HorizontalAlignment = HorizontalAlignment.Left;
        _link.VerticalAlignment = VerticalAlignment.Bottom;
        _link.MaxWidth = 600;
        _link.IsHitTestVisible = false;
        _link.Visibility = Visibility.Collapsed;
        root.Children.Add(_link);
        _search = new SearchBar(this);
        root.Children.Add(_search);
        Content = _outer;
        IsTabStop = true;
        UseSystemFocusVisuals = false;
        // Hit-testing needs a background. Transparent, so a translucent
        // terminal (background-opacity) shows the window backdrop.
        Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent);

        Loaded += OnLoaded;
        _area.SizeChanged += (_, _) => UpdateSize();
        GotFocus += (_, e) =>
        {
            // The inspector inside us has its own focus.
            if (_inspectorView != null && !ForTerminal(e) && IsInInspector(e.OriginalSource)) return;
            SetBell(false);
            if (Surface != 0) Native.ghostty_surface_set_focus(Surface, 1);
            // Not when the focus is in the search bar: that's a text box
            // with its own IME support.
            if (ForTerminal(e)) Tsf.Focus(this);
        };
        LostFocus += (_, e) =>
        {
            if (_inspectorView != null && IsInInspector(e.OriginalSource)) return;
            Tsf.Unfocus(this);
            if (Surface != 0) Native.ghostty_surface_set_focus(Surface, 0);
        };

        PreviewKeyDown += (_, e) => OnKey(e, down: true);
        PreviewKeyUp += (_, e) => OnKey(e, down: false);
        CharacterReceived += OnCharacterReceived;

        AllowDrop = true;
        DragOver += OnDragOver;
        Drop += OnDrop;

        PointerMoved += OnPointerMoved;
        PointerExited += (_, _) => _scroller.PointerAt(0);
        PointerPressed += OnPointerButton;
        PointerReleased += OnPointerButton;
        PointerWheelChanged += OnPointerWheel;
    }

    public static TerminalView? FromUserdata(void* userdata)
    {
        if (userdata == null) return null;
        return GCHandle.FromIntPtr((nint)userdata).Target as TerminalView;
    }

    public static TerminalView? FromSurface(nint surface) =>
        surface == 0 ? null : FromUserdata(Native.ghostty_surface_userdata(surface));

    // -----------------------------------------------------------------------
    // Lifecycle

    private XamlRoot? _root;

    /// <summary>Follow the window we're in (its scale), including after moving to another.</summary>
    private void TrackXamlRoot()
    {
        if (ReferenceEquals(_root, XamlRoot)) return;
        if (_root != null) _root.Changed -= OnXamlRootChanged;
        _root = XamlRoot;
        if (_root != null) _root.Changed += OnXamlRootChanged;
    }

    private void OnXamlRootChanged(XamlRoot sender, XamlRootChangedEventArgs args) => UpdateSize();

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        TrackXamlRoot();
        if (Surface != 0)
        {
            // Back in the tree: a tab moved to another window, or undo.
            UpdateSize();
            return;
        }
        if (Window == null) return;

        _scale = XamlRoot?.RasterizationScale ?? 1.0;

        // Pick up variables changed since we started (an installer added
        // itself to PATH, say), as the new terminal's environment comes from ours.
        EnvironmentRefresh.Apply();

        _self = GCHandle.Alloc(this, GCHandleType.Normal);
        var config = _inheritFrom != 0
            ? Native.ghostty_surface_inherited_config(_inheritFrom, _context)
            : Native.ghostty_surface_config_new();
        config.PlatformTag = PlatformTag.Windows;
        config.Platform = Window.Hwnd;
        config.Userdata = (void*)GCHandle.ToIntPtr(_self);
        config.ScaleFactor = _scale;
        config.Context = _context;

        var cwd = WorkingDirectory != null ? System.Text.Encoding.UTF8.GetBytes(WorkingDirectory + "\0") : null;
        var command = Command != null ? System.Text.Encoding.UTF8.GetBytes(Command + "\0") : null;
        fixed (byte* cwdPtr = cwd)
        fixed (byte* commandPtr = command)
        {
            if (cwdPtr != null) config.WorkingDirectory = cwdPtr;
            if (commandPtr != null)
            {
                // An interactive shell: close when it exits, like the default one.
                config.Command = commandPtr;
                config.WaitAfterCommand = 0;
            }
            Surface = Native.ghostty_surface_new(GhosttyRuntime.App, &config);
        }
        if (Surface == 0)
        {
            _self.Free();
            Log.Error("ghostty_surface_new failed");
            return;
        }

        nint swapChain = Native.ghostty_surface_swap_chain(Surface);
        if (swapChain != 0) AttachSwapChain(swapChain);

        UpdateSize();
        if (FocusOnLoad || ReferenceEquals(Panel?.Focused, this)) Focus(FocusState.Programmatic);
        // A surface starts out focused; tell it otherwise, or it draws a
        // focused cursor until it has had focus and lost it.
        else Native.ghostty_surface_set_focus(Surface, 0);
    }

    /// <summary>Free the surface. Safe to call more than once.</summary>
    public void Close()
    {
        if (Surface == 0) return;
        // The inspector belongs to the surface: free it first.
        _inspectorView?.Close();
        Native.ghostty_surface_free(Surface);
        Surface = 0;
        if (_self.IsAllocated) _self.Free();
        _bitmap = null;
        _image.Source = null;
    }

    /// <summary>
    /// Take whatever space the parent gives us. The image is sized to the
    /// last frame, which lags behind resizes; if that drove our desired size,
    /// layout would never shrink us below the previous frame and we'd never
    /// see the size change that produces a smaller frame.
    /// </summary>
    protected override Windows.Foundation.Size MeasureOverride(Windows.Foundation.Size availableSize)
    {
        base.MeasureOverride(availableSize);
        return new Windows.Foundation.Size(0, 0);
    }

    /// <summary>Dim this view, as an unfocused split.</summary>
    public void SetDimmed(bool dimmed)
    {
        var style = GhosttyRuntime.Style;
        if (dimmed && style.UnfocusedSplitOpacity < 1)
        {
            _dim.Fill = new SolidColorBrush(style.UnfocusedSplitFill);
            _dim.Opacity = 1 - style.UnfocusedSplitOpacity;
            _dim.Visibility = Visibility.Visible;
        }
        else
        {
            _dim.Visibility = Visibility.Collapsed;
        }
    }

    // Whether this view is shown in its window (its tab is selected, and it
    // isn't hidden behind a zoomed split), and whether the window itself is
    // visible (not minimized or hidden). The surface renders only if both.
    private bool _shown = true, _windowVisible = true;

    /// <summary>Show or hide this view in its window; hidden surfaces stop rendering.</summary>
    public void SetVisible(bool visible)
    {
        _shown = visible;
        Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        UpdateOcclusion();
    }

    /// <summary>The window was minimized or hidden, or came back.</summary>
    public void SetWindowVisible(bool visible)
    {
        _windowVisible = visible;
        UpdateOcclusion();
    }

    private void UpdateOcclusion()
    {
        if (Surface != 0) Native.ghostty_surface_set_occlusion(Surface, _shown && _windowVisible ? (byte)1 : (byte)0);
    }

    private void UpdateSize()
    {
        // Collapsed (background tab) views measure 0x0; keep their last size.
        if (Surface == 0 || _area.ActualWidth <= 0 || _area.ActualHeight <= 0) return;
        _scale = XamlRoot?.RasterizationScale ?? _scale;
        uint w = (uint)Math.Max(1, Math.Round(_area.ActualWidth * _scale));
        uint h = (uint)Math.Max(1, Math.Round(_area.ActualHeight * _scale));
        Native.ghostty_surface_set_content_scale(Surface, _scale, _scale);
        Native.ghostty_surface_set_size(Surface, w, h);
    }

    // -----------------------------------------------------------------------
    // Rendering

    private nint _swapChain;

    /// <summary>Show the renderer's swap chain (ISwapChainPanelNative::SetSwapChain).</summary>
    private void AttachSwapChain(nint swapChain)
    {
        if (_panel == null)
        {
            // Hit-testable: it's what the mouse lands on (see ForTerminal).
            // Transparent until the first frame, like the image it replaces.
            _panel = new SwapChainPanel();
            _area.Children.Insert(0, _panel);
            _image.Visibility = Visibility.Collapsed;
        }
        _swapChain = swapChain;
        SetSwapChain(_panel, swapChain);
    }

    /// <summary>Show a swap chain in a SwapChainPanel (ISwapChainPanelNative::SetSwapChain).</summary>
    internal static void SetSwapChain(SwapChainPanel panel, nint swapChain)
    {
        nint unknown = WinRT.MarshalInspectable<SwapChainPanel>.FromManaged(panel);
        try
        {
            Guid iid = new("63aad0b8-7c24-40ff-85a8-640d944cc325"); // ISwapChainPanelNative
            if (Marshal.QueryInterface(unknown, in iid, out nint native) < 0)
            {
                Log.Error("SwapChainPanel has no ISwapChainPanelNative");
                return;
            }
            try
            {
                var setSwapChain = (delegate* unmanaged[Stdcall]<nint, nint, int>)(*(nint**)native)[3];
                int hr = setSwapChain(native, swapChain);
                if (hr < 0) Log.Error($"SetSwapChain failed (hr=0x{hr:x8})");
            }
            finally
            {
                Marshal.Release(native);
            }
        }
        finally
        {
            Marshal.Release(unknown);
        }
    }

    /// <summary>
    /// After the GPU device was lost (a driver update, a GPU reset), the
    /// renderer has a new swap chain: show it.
    /// </summary>
    public void RendererHealthChanged()
    {
        if (Surface == 0 || _panel == null) return;
        nint swapChain = Native.ghostty_surface_swap_chain(Surface);
        if (swapChain != 0 && swapChain != _swapChain)
        {
            Log.Info("renderer has a new swap chain; showing it");
            AttachSwapChain(swapChain);
        }
    }

    public void PresentLatestFrame()
    {
        if (Surface == 0) return;
        // Direct3D presents by itself; a render notification only means
        // there may be a new swap chain (after the device was lost).
        if (_panel != null)
        {
            RendererHealthChanged();
            return;
        }
        SurfaceFrame frame;
        if (Native.ghostty_surface_take_frame(Surface, &frame) == 0) return;
        try
        {
            int w = (int)frame.Width, h = (int)frame.Height;
            if (_bitmap == null || _bitmap.PixelWidth != w || _bitmap.PixelHeight != h)
            {
                _bitmap = new WriteableBitmap(w, h);
                _image.Source = _bitmap;
            }
            using (var stream = _bitmap.PixelBuffer.AsStream())
            {
                stream.Write(new ReadOnlySpan<byte>(frame.Pixels, w * h * 4));
            }
            _bitmap.Invalidate();
            if (!_firstFrame)
            {
                _firstFrame = true;
                if (!_anyFrame) { _anyFrame = true; Log.Startup("first frame"); }
            }
            _image.Width = w / _scale;
            _image.Height = h / _scale;
        }
        finally
        {
            Native.ghostty_surface_frame_free(&frame);
        }
    }

    // -----------------------------------------------------------------------
    // Titles, cursor, dialogs

    public void SetTitle(string title)
    {
        Title = title.Length == 0 ? "Ghostty" : title;
        TitleChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Mark (or clear) an unseen bell, shown in the title.</summary>
    public void SetBell(bool bell)
    {
        if (_bell == bell) return;
        _bell = bell;
        TitleChanged?.Invoke(this, EventArgs.Empty);
    }

    // -----------------------------------------------------------------------
    // Search

    public void StartSearch(string needle) => _search.Open(needle);
    public void EndSearch() => _search.Close(endSearch: false);
    public void SetSearchTotal(long total) => _search.SetTotal(total);
    public void SetSearchSelected(long selected) => _search.SetSelected(selected);

    /// <summary>Show the link under the mouse, or hide it with null.</summary>
    public void SetHoveredLink(string? url)
    {
        _linkText.Text = url ?? "";
        _link.Visibility = string.IsNullOrEmpty(url) ? Visibility.Collapsed : Visibility.Visible;
    }

    public void SetMouseShape(MouseShape shape)
    {
        var s = shape switch
        {
            MouseShape.Text or MouseShape.VerticalText => InputSystemCursorShape.IBeam,
            MouseShape.Pointer or MouseShape.Alias => InputSystemCursorShape.Hand,
            MouseShape.Wait => InputSystemCursorShape.Wait,
            MouseShape.Progress => InputSystemCursorShape.AppStarting,
            MouseShape.Crosshair or MouseShape.Cell => InputSystemCursorShape.Cross,
            MouseShape.Help => InputSystemCursorShape.Help,
            MouseShape.NotAllowed or MouseShape.NoDrop => InputSystemCursorShape.UniversalNo,
            MouseShape.Move or MouseShape.AllScroll or MouseShape.Grab or MouseShape.Grabbing => InputSystemCursorShape.SizeAll,
            MouseShape.EwResize or MouseShape.ColResize or MouseShape.EResize or MouseShape.WResize => InputSystemCursorShape.SizeWestEast,
            MouseShape.NsResize or MouseShape.RowResize or MouseShape.NResize or MouseShape.SResize => InputSystemCursorShape.SizeNorthSouth,
            MouseShape.NeswResize or MouseShape.NeResize or MouseShape.SwResize => InputSystemCursorShape.SizeNortheastSouthwest,
            MouseShape.NwseResize or MouseShape.NwResize or MouseShape.SeResize => InputSystemCursorShape.SizeNorthwestSoutheast,
            _ => InputSystemCursorShape.Arrow,
        };
        ProtectedCursor = InputSystemCursor.Create(s);
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern int ShowCursor(int show);

    // ShowCursor keeps a per-thread display count, so track our own state
    // and only ever step it by one.
    private static bool _cursorHidden;

    /// <summary>mouse_visibility: hidden while typing (mouse-hide-while-typing).</summary>
    public void SetMouseVisible(bool visible)
    {
        if (visible == !_cursorHidden) return;
        _cursorHidden = !visible;
        ShowCursor(visible ? 1 : 0);
    }

    // -----------------------------------------------------------------------
    // Keyboard

    internal static Mods CurrentMods()
    {
        var m = Mods.None;
        if (Win32.IsDown(Win32.VK_SHIFT)) m |= Mods.Shift;
        if (Win32.IsDown(Win32.VK_CONTROL)) m |= Mods.Ctrl;
        if (Win32.IsDown(Win32.VK_MENU)) m |= Mods.Alt;
        if (Win32.IsDown(Win32.VK_LWIN) || Win32.IsDown(Win32.VK_RWIN)) m |= Mods.Super;
        if (Win32.IsToggled(Win32.VK_CAPITAL)) m |= Mods.Caps;
        if (Win32.IsToggled(Win32.VK_NUMLOCK)) m |= Mods.Num;
        if (Win32.IsDown(Win32.VK_RSHIFT)) m |= Mods.ShiftRight;
        if (Win32.IsDown(Win32.VK_RCONTROL)) m |= Mods.CtrlRight;
        if (Win32.IsDown(Win32.VK_RMENU)) m |= Mods.AltRight;
        if (Win32.IsDown(Win32.VK_RWIN)) m |= Mods.SuperRight;
        return m;
    }

    private static bool IsModifier(int vk) => vk is
        Win32.VK_SHIFT or Win32.VK_CONTROL or Win32.VK_MENU or Win32.VK_LWIN or Win32.VK_RWIN or
        Win32.VK_LSHIFT or Win32.VK_RSHIFT or Win32.VK_LCONTROL or Win32.VK_RCONTROL or
        Win32.VK_LMENU or Win32.VK_RMENU or Win32.VK_CAPITAL or Win32.VK_NUMLOCK;

    /// <summary>
    /// True for input aimed at the terminal itself, not at an overlay inside
    /// it (the search bar). Preview events tunnel through us on their way
    /// to the overlay's controls.
    /// </summary>
    private bool ForTerminal(RoutedEventArgs e) =>
        ReferenceEquals(e.OriginalSource, this) || ReferenceEquals(e.OriginalSource, _image) ||
        (_panel != null && ReferenceEquals(e.OriginalSource, _panel));

    private void OnKey(KeyRoutedEventArgs e, bool down)
    {
        if (Surface == 0 || !ForTerminal(e)) return;
        if (down) SetBell(false);
        int vk = (int)e.Key;

        // Text from IMEs and synthesized Unicode input arrives as
        // VK_PACKET/VK_PROCESSKEY and is delivered via CharacterReceived.
        if (vk == Win32.VK_PACKET || vk == Win32.VK_PROCESSKEY) return;

        // Alt+F4 is Windows': WinUI closes the window whatever key handlers
        // do, through the same path as close_window (MainWindow.OnClosing).
        // If the terminal got it too, its default close_window binding
        // would close this window and Windows the next one.
        if (vk == (int)VirtualKey.F4 && (CurrentMods() & Mods.Alt) != 0) return;

        // Text an IME just finished goes before the key that finished it.
        Tsf.FlushPendingComposition();
        // Keys during a composition are the IME's (it passes on the ones
        // it doesn't use once the composition ends).
        if (Tsf.HasActiveComposition)
        {
            e.Handled = true;
            return;
        }

        var status = e.KeyStatus;
        var key = new InputKey
        {
            Action = !down ? InputAction.Release : status.WasKeyDown ? InputAction.Repeat : InputAction.Press,
            Mods = CurrentMods(),
            // libghostty's Windows keycodes are scancodes, with 0xE0 for
            // extended keys (see src/input/keycodes.zig).
            Keycode = status.IsExtendedKey ? 0xE000u | status.ScanCode : status.ScanCode,
        };

        // A held key that never got a character was a dead key.
        if (_pendingKey != null) FlushPendingAsDead();

        byte* textUtf8 = stackalloc byte[32];
        if (down)
        {
            byte* state = stackalloc byte[256];
            Win32.GetKeyboardState(state);

            // Ghostty encodes control sequences itself from the key and
            // mods, so compute the text as if Ctrl were up, except for
            // AltGr (Ctrl+Alt), which layouts use to type characters.
            bool altGr = (key.Mods & Mods.Ctrl) != 0 && (key.Mods & Mods.Alt) != 0;
            if (!altGr)
            {
                state[Win32.VK_CONTROL] = 0;
                state[Win32.VK_LCONTROL] = 0;
                state[Win32.VK_RCONTROL] = 0;
            }
            var text = Win32.KeyText((uint)vk, status.ScanCode, state);
            bool printable = text != null && text[0] >= 0x20 && text[0] != 0x7f;

            // The codepoint with no modifiers, used to match keybindings.
            byte* empty = stackalloc byte[256];
            var unshifted = Win32.KeyText((uint)vk, status.ScanCode, empty);
            if (unshifted is { Length: 1 }) key.UnshiftedCodepoint = unshifted[0];

            bool plain = altGr || (key.Mods & (Mods.Ctrl | Mods.Alt)) == 0;
            if (printable && plain)
            {
                // Typed text comes from the characters Windows produces for
                // this key (CharacterReceived, next): with dead keys,
                // TranslateMessage has already composed them ("é") or
                // turned the key into a dead key before we see it, so
                // ToUnicodeEx here can't know. Hold the key until then, and
                // leave it unhandled so the characters come.
                key.ConsumedMods = key.Mods & (altGr ? Mods.Shift | Mods.Ctrl | Mods.Alt : Mods.Shift);
                _pendingKey = key;
                _pendingAccent = text![0].ToString();
                return;
            }

            if (_composing && !IsModifier(vk))
            {
                // Another key after a dead key. As in other Windows apps,
                // Enter and Tab type the accent and then themselves,
                // Backspace takes the accent back, and anything else (an
                // arrow, a shortcut) just ends the composition.
                EndComposing();
                if (vk == (int)VirtualKey.Back)
                {
                    e.Handled = true;
                    return;
                }
                if (vk is (int)VirtualKey.Enter or (int)VirtualKey.Tab) SendText(_pendingAccent);
            }

            if (printable)
            {
                int n = System.Text.Encoding.UTF8.GetBytes(text!, new Span<byte>(textUtf8, 31));
                textUtf8[n] = 0;
                key.Text = textUtf8;
                // Shift (and AltGr) were used to produce the text.
                key.ConsumedMods = key.Mods & (altGr ? Mods.Shift | Mods.Ctrl | Mods.Alt : Mods.Shift);
            }
        }

        Native.ghostty_surface_key(Surface, key);

        // The terminal consumes every key, including Tab and arrows.
        e.Handled = true;
    }

    private void OnCharacterReceived(UIElement sender, CharacterReceivedRoutedEventArgs e)
    {
        if (!ForTerminal(e) || Surface == 0) return;

        if (e.KeyStatus.ScanCode != 0)
        {
            // A character from a key press: the held key's text, or (after
            // a dead key that didn't combine, as in "'x") an extra one.
            char ch = e.Character;
            if (char.IsHighSurrogate(ch))
            {
                _pendingHighSurrogate = ch;
                e.Handled = true;
                return;
            }
            string chars = _pendingHighSurrogate != 0 ? $"{_pendingHighSurrogate}{ch}" : ch.ToString();
            _pendingHighSurrogate = '\0';

            if (_pendingKey is { } held)
            {
                _pendingKey = null;
                if (_composing) EndComposing();
                var utf8 = System.Text.Encoding.UTF8.GetBytes(chars + "\0");
                fixed (byte* p = utf8)
                {
                    held.Text = p;
                    Native.ghostty_surface_key(Surface, held);
                }
            }
            else
            {
                SendText(chars);
            }
            e.Handled = true;
            return;
        }

        // Regular keys produce their text in OnKey. Only text with no key
        // press behind it (IME commits, VK_PACKET input) is sent here, and
        // such input never has a WM_KEYDOWN with a real key code.
        if (Surface == 0 || e.KeyStatus.ScanCode != 0) return;

        char c = e.Character;
        if (char.IsHighSurrogate(c)) { _pendingHighSurrogate = c; e.Handled = true; return; }
        string s = _pendingHighSurrogate != 0 && char.IsLowSurrogate(c)
            ? new string(new[] { _pendingHighSurrogate, c })
            : c.ToString();
        _pendingHighSurrogate = '\0';

        SendText(s);
        e.Handled = true;
    }

    /// <summary>Paste text as if from the clipboard, with paste protection.</summary>
    internal void PasteText(string text)
    {
        if (Surface == 0 || text.Length == 0) return;
        var utf8 = System.Text.Encoding.UTF8.GetBytes(text + "\0");
        fixed (byte* p = utf8) Native.ghostty_surface_paste_text(Surface, p, (nuint)(utf8.Length - 1));
    }

    // -----------------------------------------------------------------------
    // Pointer

    private void OnPointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (Surface == 0) return;
        var p = e.GetCurrentPoint(this).Position;
        _scroller.PointerAt(p.X);
        Native.ghostty_surface_mouse_pos(Surface, p.X, p.Y, CurrentMods());
    }

    /// <summary>The scrollbar action: where the viewport is in the scrollback.</summary>
    public void SetScrollbar(ulong total, ulong offset, ulong len) => _scroller.Set(total, offset, len);

    private void OnPointerButton(object sender, PointerRoutedEventArgs e)
    {
        if (Surface == 0 || !ForTerminal(e)) return;
        var point = e.GetCurrentPoint(this);
        var (button, state) = point.Properties.PointerUpdateKind switch
        {
            PointerUpdateKind.LeftButtonPressed => (MouseButton.Left, MouseState.Press),
            PointerUpdateKind.LeftButtonReleased => (MouseButton.Left, MouseState.Release),
            PointerUpdateKind.RightButtonPressed => (MouseButton.Right, MouseState.Press),
            PointerUpdateKind.RightButtonReleased => (MouseButton.Right, MouseState.Release),
            PointerUpdateKind.MiddleButtonPressed => (MouseButton.Middle, MouseState.Press),
            PointerUpdateKind.MiddleButtonReleased => (MouseButton.Middle, MouseState.Release),
            PointerUpdateKind.XButton1Pressed => (MouseButton.Four, MouseState.Press),
            PointerUpdateKind.XButton1Released => (MouseButton.Four, MouseState.Release),
            PointerUpdateKind.XButton2Pressed => (MouseButton.Five, MouseState.Press),
            PointerUpdateKind.XButton2Released => (MouseButton.Five, MouseState.Release),
            _ => (MouseButton.Unknown, MouseState.Release),
        };
        if (button == MouseButton.Unknown) return;

        if (state == MouseState.Press)
        {
            Focus(FocusState.Pointer);
            CapturePointer(e.Pointer);
        }
        else
        {
            ReleasePointerCapture(e.Pointer);
        }

        Native.ghostty_surface_mouse_pos(Surface, point.Position.X, point.Position.Y, CurrentMods());
        bool consumed = Native.ghostty_surface_mouse_button(Surface, state, button, CurrentMods()) != 0;
        e.Handled = true;

        // With right-click-action = context-menu, the core selects the word
        // under the pointer and leaves the press to us for the menu.
        if (button == MouseButton.Right && state == MouseState.Press && !consumed)
        {
            ReleasePointerCapture(e.Pointer);
            ShowContextMenu(point.Position);
        }
    }

    private void ShowContextMenu(Windows.Foundation.Point at)
    {
        var menu = new MenuFlyout();
        void Add(string text, string action, string? glyph = null)
        {
            var item = new MenuFlyoutItem { Text = text };
            if (glyph != null) item.Icon = new FontIcon { Glyph = glyph };
            var shortcut = Native.ShortcutFor(GhosttyRuntime.Config, action);
            if (shortcut != null) item.KeyboardAcceleratorTextOverride = shortcut;
            item.Click += (_, _) => Native.BindingAction(Surface, action);
            menu.Items.Add(item);
        }

        // Same items as the macOS app's terminal menu.
        if (Native.ghostty_surface_has_selection(Surface) != 0) Add("Copy", "copy_to_clipboard", "\uE8C8");
        Add("Paste", "paste_from_clipboard", "\uE77F");
        menu.Items.Add(new MenuFlyoutSeparator());
        Add("Split Right", "new_split:right");
        Add("Split Left", "new_split:left");
        Add("Split Down", "new_split:down");
        Add("Split Up", "new_split:up");
        menu.Items.Add(new MenuFlyoutSeparator());
        Add("Close Split", "close_surface");
        menu.Items.Add(new MenuFlyoutSeparator());
        Add("Reset Terminal", "reset");
        menu.Items.Add(new MenuFlyoutSeparator());
        Add("Change Tab Title…", "prompt_tab_title");
        Add("Change Terminal Title…", "prompt_surface_title");

        menu.ShowAt(this, at);
    }

    private void OnPointerWheel(object sender, PointerRoutedEventArgs e)
    {
        if (Surface == 0) return;
        var props = e.GetCurrentPoint(this).Properties;
        double delta = props.MouseWheelDelta / 120.0;
        if (props.IsHorizontalMouseWheel) Native.ghostty_surface_mouse_scroll(Surface, -delta, 0, 0);
        else Native.ghostty_surface_mouse_scroll(Surface, 0, delta, 0);
        e.Handled = true;
    }
}
