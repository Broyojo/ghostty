// A fully transparent window backdrop, for background-opacity < 1 without
// background-blur: the desktop shows through the terminal unblurred, as on
// macOS.
//
// A transparent backdrop brush alone isn't enough: DWM still draws the
// window's own (opaque) background behind it. As in WinUIEx's
// TransparentTintBackdrop, DWM blur-behind is turned on with an empty
// region, which gives the window per-pixel alpha without any blur, and the
// window background is painted black, which DWM then treats as transparent.
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;

namespace Ghostty;

internal sealed unsafe partial class TransparentBackdrop : SystemBackdrop
{
    private static Windows.UI.Composition.Compositor? _compositor;
    private ICompositionSupportsSystemBackdrop? _target;
    private Windows.UI.Composition.CompositionColorBrush? _brush;
    private nint _hwnd;

    protected override void OnTargetConnected(ICompositionSupportsSystemBackdrop connectedTarget, XamlRoot xamlRoot)
    {
        base.OnTargetConnected(connectedTarget, xamlRoot);
        _target = connectedTarget;
        _hwnd = Microsoft.UI.Win32Interop.GetWindowFromWindowId(xamlRoot.ContentIslandEnvironment.AppWindowId);

        ConfigureDwm(_hwnd);
        SetWindowSubclass(_hwnd, &SubclassProc, SubclassId, 0);

        _brush = SystemCompositor().CreateColorBrush(Microsoft.UI.Colors.Transparent);
        connectedTarget.SystemBackdrop = _brush;
    }

    protected override void OnTargetDisconnected(ICompositionSupportsSystemBackdrop disconnectedTarget)
    {
        disconnectedTarget.SystemBackdrop = null;
        _brush?.Dispose();
        _brush = null;
        _target = null;
        if (_hwnd != 0)
        {
            RemoveWindowSubclass(_hwnd, &SubclassProc, SubclassId);
            // Back to a normal, opaque window for the next backdrop.
            var none = new DWM_BLURBEHIND { dwFlags = DWM_BB_ENABLE, fEnable = 0 };
            DwmEnableBlurBehindWindow(_hwnd, &none);
            _hwnd = 0;
        }
        base.OnTargetDisconnected(disconnectedTarget);
    }

    /// <summary>
    /// The system (Windows.UI) compositor, which backdrop brushes come from.
    /// It needs a Windows.System dispatcher queue on this thread, which a
    /// WinUI app doesn't otherwise have.
    /// </summary>
    private static Windows.UI.Composition.Compositor SystemCompositor()
    {
        if (_compositor != null) return _compositor;
        if (Windows.System.DispatcherQueue.GetForCurrentThread() == null)
        {
            var options = new DispatcherQueueOptions
            {
                dwSize = sizeof(DispatcherQueueOptions),
                threadType = 2,    // DQTYPE_THREAD_CURRENT
                apartmentType = 2, // DQTAT_COM_STA
            };
            CreateDispatcherQueueController(options, out _);
        }
        return _compositor = new Windows.UI.Composition.Compositor();
    }

    // -----------------------------------------------------------------------
    // DWM

    private const uint DWM_BB_ENABLE = 1, DWM_BB_BLURREGION = 2;

    [StructLayout(LayoutKind.Sequential)]
    private struct DWM_BLURBEHIND
    {
        public uint dwFlags;
        public int fEnable;
        public nint hRgnBlur;
        public int fTransitionOnMaximized;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MARGINS { public int Left, Right, Top, Bottom; }

    [DllImport("dwmapi.dll")]
    private static extern int DwmEnableBlurBehindWindow(nint hwnd, DWM_BLURBEHIND* blur);

    [DllImport("dwmapi.dll")]
    private static extern int DwmExtendFrameIntoClientArea(nint hwnd, MARGINS* margins);

    [DllImport("gdi32.dll")]
    private static extern nint CreateRectRgn(int left, int top, int right, int bottom);

    [DllImport("gdi32.dll")]
    private static extern int DeleteObject(nint obj);

    private static void ConfigureDwm(nint hwnd)
    {
        var margins = new MARGINS();
        DwmExtendFrameIntoClientArea(hwnd, &margins);
        // Blur behind an empty region: per-pixel alpha, no blur.
        nint region = CreateRectRgn(-2, -2, -1, -1);
        var blur = new DWM_BLURBEHIND { dwFlags = DWM_BB_ENABLE | DWM_BB_BLURREGION, fEnable = 1, hRgnBlur = region };
        DwmEnableBlurBehindWindow(hwnd, &blur);
        DeleteObject(region);
    }

    // -----------------------------------------------------------------------
    // The window background: black, which is transparent under blur-behind.

    private const nuint SubclassId = 0x6768_7462; // "ghtb"
    private const uint WM_ERASEBKGND = 0x0014, WM_DWMCOMPOSITIONCHANGED = 0x031E;

    [DllImport("comctl32.dll")]
    private static extern int SetWindowSubclass(nint hwnd, delegate* unmanaged<nint, uint, nint, nint, nuint, nuint, nint> proc, nuint id, nuint data);

    [DllImport("comctl32.dll")]
    private static extern int RemoveWindowSubclass(nint hwnd, delegate* unmanaged<nint, uint, nint, nint, nuint, nuint, nint> proc, nuint id);

    [DllImport("comctl32.dll")]
    private static extern nint DefSubclassProc(nint hwnd, uint msg, nint wParam, nint lParam);

    [DllImport("user32.dll")]
    private static extern int GetClientRect(nint hwnd, Interop.Win32.RECT* rect);

    [DllImport("user32.dll")]
    private static extern int FillRect(nint hdc, Interop.Win32.RECT* rect, nint brush);

    [DllImport("gdi32.dll")]
    private static extern nint GetStockObject(int index);

    [UnmanagedCallersOnly]
    private static nint SubclassProc(nint hwnd, uint msg, nint wParam, nint lParam, nuint id, nuint data)
    {
        switch (msg)
        {
            case WM_ERASEBKGND:
                Interop.Win32.RECT rect;
                if (GetClientRect(hwnd, &rect) != 0)
                {
                    const int BLACK_BRUSH = 4;
                    FillRect(wParam, &rect, GetStockObject(BLACK_BRUSH));
                    return 1;
                }
                break;
            case WM_DWMCOMPOSITIONCHANGED:
                ConfigureDwm(hwnd);
                return 0;
        }
        return DefSubclassProc(hwnd, msg, wParam, lParam);
    }

    // -----------------------------------------------------------------------

    [StructLayout(LayoutKind.Sequential)]
    private struct DispatcherQueueOptions
    {
        public int dwSize;
        public int threadType;
        public int apartmentType;
    }

    [DllImport("CoreMessaging.dll")]
    private static extern int CreateDispatcherQueueController(DispatcherQueueOptions options, out nint controller);
}
