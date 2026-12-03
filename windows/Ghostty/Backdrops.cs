// Window backdrops. An opaque terminal gets Mica behind the tab strip. With
// background-opacity < 1 the terminal is drawn translucent over the
// desktop: blurred (DesktopAcrylic) with background-blur, as is, unblurred
// (TransparentBackdrop) without it, which is the default.
using Ghostty.Interop;
using Microsoft.UI.Xaml.Media;

namespace Ghostty;

internal static class Backdrops
{
    public static bool IsTranslucent(nint config) =>
        Native.ConfigGet(config, "background-opacity", out double opacity) && opacity < 1;

    public static SystemBackdrop ForConfig(nint config)
    {
        if (!IsTranslucent(config)) return new MicaBackdrop();
        // background-blur: 0 is off; anything else (a radius, or macOS's
        // glass styles as negative numbers) means blur.
        bool blur = Native.ConfigGet(config, "background-blur", out short radius) && radius != 0;
        return blur ? new DesktopAcrylicBackdrop() : new TransparentBackdrop();
    }
}
