// The terminal inspector (the inspector action, Ctrl+Shift+I): libghostty's
// Dear ImGui UI, drawn with Direct3D 11 into a swap chain shown in a
// SwapChainPanel. Like the macOS app, it redraws 30 times a second while
// shown (it shows live data) and gets the mouse and keyboard while it has
// focus; keys bound to actions (toggling the inspector among them) still
// go to the terminal.
using System.Runtime.InteropServices;
using Ghostty.Interop;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using VirtualKey = Windows.System.VirtualKey;

namespace Ghostty;

internal sealed unsafe class InspectorView : UserControl
{
    private readonly TerminalView _terminal;
    private readonly SwapChainPanel _panel = new();
    private readonly DispatcherQueueTimer _timer;
    private nint _inspector;

    public InspectorView(TerminalView terminal)
    {
        _terminal = terminal;
        Content = _panel;
        IsTabStop = true;
        UseSystemFocusVisuals = false;
        Background = new SolidColorBrush(Windows.UI.Color.FromArgb(0xff, 0x28, 0x2c, 0x34));

        _timer = DispatcherQueue.GetForCurrentThread().CreateTimer();
        _timer.Interval = TimeSpan.FromMilliseconds(1000.0 / 30);
        _timer.Tick += (_, _) => Render();

        Loaded += (_, _) => Start();
        Unloaded += (_, _) => _timer.Stop();
        SizeChanged += (_, _) => UpdateSize();
        GotFocus += (_, _) => { if (_inspector != 0) Native.ghostty_inspector_set_focus(_inspector, 1); };
        LostFocus += (_, _) => { if (_inspector != 0) Native.ghostty_inspector_set_focus(_inspector, 0); };

        PointerMoved += OnPointerMoved;
        PointerPressed += (_, e) => OnPointerButton(e, MouseState.Press);
        PointerReleased += (_, e) => OnPointerButton(e, MouseState.Release);
        PointerWheelChanged += OnPointerWheel;
        KeyDown += (_, e) => OnKey(e, down: true);
        KeyUp += (_, e) => OnKey(e, down: false);
        CharacterReceived += OnCharacterReceived;
    }

    private void Start()
    {
        if (_inspector == 0)
        {
            if (_terminal.Surface == 0) return;
            _inspector = Native.ghostty_surface_inspector(_terminal.Surface);
            if (_inspector == 0) return;
            nint swapChain = Native.ghostty_inspector_d3d11_init(_inspector);
            if (swapChain == 0)
            {
                Log.Error("the inspector couldn't set up Direct3D");
                return;
            }
            TerminalView.SetSwapChain(_panel, swapChain);
        }
        UpdateSize();
        _timer.Start();
    }

    /// <summary>Free the inspector (it's being hidden).</summary>
    public void Close()
    {
        _timer.Stop();
        if (_inspector == 0) return;
        Native.ghostty_inspector_d3d11_shutdown(_inspector);
        // The surface may already be gone (the terminal closed).
        if (_terminal.Surface != 0) Native.ghostty_inspector_free(_terminal.Surface);
        _inspector = 0;
    }

    private double ContentScale => XamlRoot?.RasterizationScale ?? 1.0;

    private void UpdateSize()
    {
        if (_inspector == 0 || ActualWidth <= 0 || ActualHeight <= 0) return;
        double s = ContentScale;
        Native.ghostty_inspector_set_content_scale(_inspector, s, s);
        Native.ghostty_inspector_set_size(_inspector,
            (uint)Math.Max(1, Math.Round(ActualWidth * s)),
            (uint)Math.Max(1, Math.Round(ActualHeight * s)));
    }

    private void Render()
    {
        if (_inspector == 0 || _terminal.Surface == 0) return;
        Native.ghostty_inspector_d3d11_render(_inspector);
    }

    // -----------------------------------------------------------------------
    // Input. Handled, so that the terminal around us doesn't see it too.

    private void OnPointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (_inspector == 0) return;
        var p = e.GetCurrentPoint(this).Position;
        Native.ghostty_inspector_mouse_pos(_inspector, p.X, p.Y);
        e.Handled = true;
    }

    private void OnPointerButton(PointerRoutedEventArgs e, MouseState state)
    {
        if (_inspector == 0) return;
        if (state == MouseState.Press)
        {
            Focus(FocusState.Pointer);
            CapturePointer(e.Pointer);
        }
        else
        {
            ReleasePointerCapture(e.Pointer);
        }
        var point = e.GetCurrentPoint(this);
        Native.ghostty_inspector_mouse_pos(_inspector, point.Position.X, point.Position.Y);
        var button = point.Properties.PointerUpdateKind switch
        {
            PointerUpdateKind.LeftButtonPressed or PointerUpdateKind.LeftButtonReleased => MouseButton.Left,
            PointerUpdateKind.RightButtonPressed or PointerUpdateKind.RightButtonReleased => MouseButton.Right,
            PointerUpdateKind.MiddleButtonPressed or PointerUpdateKind.MiddleButtonReleased => MouseButton.Middle,
            _ => MouseButton.Unknown,
        };
        if (button != MouseButton.Unknown)
            Native.ghostty_inspector_mouse_button(_inspector, state, button, Mods.None);
        e.Handled = true;
    }

    private void OnPointerWheel(object sender, PointerRoutedEventArgs e)
    {
        if (_inspector == 0) return;
        var props = e.GetCurrentPoint(this).Properties;
        double delta = props.MouseWheelDelta / 120.0;
        if (props.IsHorizontalMouseWheel) Native.ghostty_inspector_mouse_scroll(_inspector, -delta, 0, 0);
        else Native.ghostty_inspector_mouse_scroll(_inspector, 0, delta, 0);
        e.Handled = true;
    }

    private void OnKey(KeyRoutedEventArgs e, bool down)
    {
        if (_inspector == 0) return;
        var mods = TerminalView.CurrentMods();
        var status = e.KeyStatus;

        // Keys bound to actions (toggle_inspector, new_tab, …) go to the terminal.
        var key = new InputKey
        {
            Action = !down ? InputAction.Release : status.WasKeyDown ? InputAction.Repeat : InputAction.Press,
            Mods = mods,
            Keycode = status.IsExtendedKey ? 0xE000u | status.ScanCode : status.ScanCode,
        };
        // Bindings like ctrl+shift+i match the key's unshifted character.
        byte* buffer = stackalloc byte[256];
        var unshifted = Win32.KeyText((uint)e.Key, status.ScanCode, buffer);
        if (unshifted is { Length: 1 }) key.UnshiftedCodepoint = unshifted[0];
        if (_terminal.Surface != 0 && Native.ghostty_surface_key_is_binding(_terminal.Surface, key, 0) != 0)
        {
            if (down) Native.ghostty_surface_key(_terminal.Surface, key);
            e.Handled = true;
            return;
        }

        int k = KeyFor((int)e.Key);
        if (k != 0) Native.ghostty_inspector_key(_inspector, key.Action, k, mods);
        // Alt+F4 still closes the window.
        e.Handled = !(e.Key == VirtualKey.F4 && (mods & Mods.Alt) != 0);
    }

    private void OnCharacterReceived(UIElement sender, CharacterReceivedRoutedEventArgs e)
    {
        e.Handled = true;
        if (_inspector == 0 || char.IsControl(e.Character)) return;
        Span<byte> text = stackalloc byte[8];
        int n = System.Text.Encoding.UTF8.GetBytes([e.Character], text);
        text[n] = 0;
        fixed (byte* p = text) Native.ghostty_inspector_text(_inspector, p);
    }

    /// <summary>A virtual key as a ghostty_input_key_e, for the keys the inspector uses (0 for others).</summary>
    private static int KeyFor(int vk) => vk switch
    {
        >= 0x41 and <= 0x5A => 20 + (vk - 0x41),  // A–Z
        >= 0x30 and <= 0x39 => 6 + (vk - 0x30),   // 0–9
        >= 0x70 and <= 0x7B => 121 + (vk - 0x70), // F1–F12
        (int)VirtualKey.Enter => 58,
        (int)VirtualKey.Tab => 64,
        (int)VirtualKey.Back => 53,
        (int)VirtualKey.Delete => 68,
        (int)VirtualKey.Escape => 120,
        (int)VirtualKey.Home => 71,
        (int)VirtualKey.End => 69,
        (int)VirtualKey.PageUp => 74,
        (int)VirtualKey.PageDown => 73,
        (int)VirtualKey.Insert => 72,
        (int)VirtualKey.Space => 63,
        (int)VirtualKey.Up => 78,
        (int)VirtualKey.Down => 75,
        (int)VirtualKey.Left => 76,
        (int)VirtualKey.Right => 77,
        _ => 0,
    };
}
