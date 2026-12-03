// Window backdrops. An opaque terminal gets Mica behind the tab strip. With
// background-opacity < 1 the terminal is drawn translucent over a
// DesktopAcrylic backdrop, so the desktop shows through, blurred.
//
// TODO: unblurred transparency (background-blur = false, as on macOS). A
// fully transparent backdrop brush isn't enough for a WinUI window: DWM
// draws the window's own background behind it.
using Ghostty.Interop;
using Microsoft.UI.Xaml.Media;

namespace Ghostty;

internal static class Backdrops
{
    public static SystemBackdrop ForConfig(nint config)
    {
        if (!Native.ConfigGet(config, "background-opacity", out double opacity)) opacity = 1;
        return opacity >= 1 ? new MicaBackdrop() : new DesktopAcrylicBackdrop();
    }
}
