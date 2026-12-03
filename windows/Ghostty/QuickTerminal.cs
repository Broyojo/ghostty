// The quick terminal (toggle_quick_terminal): a terminal window that slides
// in from a screen edge, usually bound to a global key. Like the macOS app's
// QuickTerminalController, sized and placed by the quick-terminal-* options.
using System.Runtime.InteropServices;
using Ghostty.Interop;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Windows.Graphics;

namespace Ghostty;

internal static class QuickTerminal
{
    private static MainWindow? _window;
    private static bool _visible;
    private static DispatcherQueueTimer? _animation;

    // quick-terminal-size: two { tag, value } pairs, tag 0 none, 1 %, 2 px.
    [StructLayout(LayoutKind.Sequential)]
    private struct SizeValue
    {
        public int Tag;
        public float ValueF;

        public double? ToPixels(double parent, double scale) => Tag switch
        {
            1 => parent * ValueF / 100.0,
            2 => BitConverter.SingleToInt32Bits(ValueF) * scale, // pixels is a u32 in the same slot
            _ => null,
        };
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Size
    {
        public SizeValue Primary;
        public SizeValue Secondary;
    }

    public static bool IsWindow(MainWindow w) => ReferenceEquals(w, _window);

    public static void Toggle()
    {
        if (_window != null && _visible) Hide();
        else Show();
    }

    private static void Show()
    {
        if (_window == null)
        {
            _window = new MainWindow(quick: true);
            _window.Closed += (_, _) =>
            {
                _window = null;
                _visible = false;
            };
            _window.Activated += (_, e) =>
            {
                if (e.WindowActivationState == Microsoft.UI.Xaml.WindowActivationState.Deactivated
                    && _visible && Autohide)
                    Hide();
            };
            _window.AddTab(0);
        }

        var (from, to) = Frames();
        _window.AppWindow.MoveAndResize(from);
        _window.AppWindow.Show();
        _window.Activate();
        Win32.ForceForeground(_window.Hwnd);
        _visible = true;
        Animate(from, to, onDone: null);
        _window.FocusCurrentTerminal();
    }

    private static void Hide()
    {
        if (_window == null) return;
        _visible = false;
        var window = _window;
        var (hidden, shown) = Frames();
        Animate(shown, hidden, onDone: () => window.AppWindow.Hide());
    }

    private static bool Autohide =>
        Native.ConfigGet(GhosttyRuntime.Config, "quick-terminal-autohide", out byte v) && v != 0;

    /// <summary>The window's rectangle when hidden (just off its edge) and when shown.</summary>
    private static (RectInt32 Hidden, RectInt32 Shown) Frames()
    {
        var config = GhosttyRuntime.Config;
        string position = ConfigString(config, "quick-terminal-position") ?? "top";
        string screen = ConfigString(config, "quick-terminal-screen") ?? "main";
        Native.ConfigGet(config, "quick-terminal-size", out Size size);

        var area = screen == "mouse" && Win32.GetCursorPos(out var p)
            ? DisplayArea.GetFromPoint(new PointInt32(p.X, p.Y), DisplayAreaFallback.Primary)
            : DisplayArea.Primary;
        var work = area.WorkArea;
        double scale = _window != null ? Win32.GetDpiForWindow(_window.Hwnd) / 96.0 : 1.0;

        // Same defaults as the macOS app (in points there, DIPs here).
        int w, h;
        switch (position)
        {
            case "left":
            case "right":
                w = (int)(size.Primary.ToPixels(work.Width, scale) ?? 400 * scale);
                h = (int)(size.Secondary.ToPixels(work.Height, scale) ?? work.Height);
                break;
            case "center":
                bool landscape = work.Width >= work.Height;
                double major = landscape ? 800 : 400, minor = landscape ? 400 : 800;
                w = (int)((landscape ? size.Primary : size.Secondary).ToPixels(work.Width, scale) ?? major * scale);
                h = (int)((landscape ? size.Secondary : size.Primary).ToPixels(work.Height, scale) ?? minor * scale);
                break;
            default: // top, bottom
                w = (int)(size.Secondary.ToPixels(work.Width, scale) ?? work.Width);
                h = (int)(size.Primary.ToPixels(work.Height, scale) ?? 400 * scale);
                break;
        }
        w = Math.Min(w, work.Width);
        h = Math.Min(h, work.Height);
        int cx = work.X + (work.Width - w) / 2, cy = work.Y + (work.Height - h) / 2;

        return position switch
        {
            "bottom" => (new(cx, work.Y + work.Height, w, h), new(cx, work.Y + work.Height - h, w, h)),
            "left" => (new(work.X - w, cy, w, h), new(work.X, cy, w, h)),
            "right" => (new(work.X + work.Width, cy, w, h), new(work.X + work.Width - w, cy, w, h)),
            "center" => (new(cx, cy, w, h), new(cx, cy, w, h)),
            _ => (new(cx, work.Y - h, w, h), new(cx, work.Y, w, h)),
        };
    }

    private static unsafe string? ConfigString(nint config, string key) =>
        Native.ConfigGet(config, key, out nint p) && p != 0 ? Native.Utf8((byte*)p) : null;

    /// <summary>Slide between two rectangles over quick-terminal-animation-duration.</summary>
    private static void Animate(RectInt32 from, RectInt32 to, Action? onDone)
    {
        var window = _window;
        if (window == null) return;
        _animation?.Stop();

        if (!Native.ConfigGet(GhosttyRuntime.Config, "quick-terminal-animation-duration", out double seconds))
            seconds = 0.2;
        if (seconds <= 0 || (from.X == to.X && from.Y == to.Y))
        {
            window.AppWindow.MoveAndResize(to);
            onDone?.Invoke();
            return;
        }

        var start = DateTime.UtcNow;
        var timer = DispatcherQueue.GetForCurrentThread().CreateTimer();
        timer.Interval = TimeSpan.FromMilliseconds(8);
        timer.Tick += (t, _) =>
        {
            double k = Math.Min(1, (DateTime.UtcNow - start).TotalSeconds / seconds);
            double e = 1 - Math.Pow(1 - k, 3); // ease out
            window.AppWindow.Move(new PointInt32(
                (int)Math.Round(from.X + (to.X - from.X) * e),
                (int)Math.Round(from.Y + (to.Y - from.Y) * e)));
            if (k >= 1)
            {
                t.Stop();
                onDone?.Invoke();
            }
        };
        _animation = timer;
        timer.Start();
    }
}
