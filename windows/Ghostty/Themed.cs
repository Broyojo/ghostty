// Theme-aware pieces for UI built in code. Brushes looked up through
// Application.Current.Resources come from the app's theme, not the
// window's (window-theme can differ from the system theme), so these use
// {ThemeResource}, which follows the element's theme and its changes.
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Markup;

namespace Ghostty;

internal static class Themed
{
    private const string Ns =
        "xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\"";

    /// <summary>A floating card: in-app acrylic with a flyout border, like WinUI's flyouts.</summary>
    public static Border Card() => (Border)XamlReader.Load(
        $"<Border {Ns} Background=\"{{ThemeResource AcrylicInAppFillColorDefaultBrush}}\" " +
        "BorderBrush=\"{ThemeResource SurfaceStrokeColorFlyoutBrush}\" BorderThickness=\"1\" CornerRadius=\"8\" />");

    /// <summary>A small solid label background (e.g. the link preview).</summary>
    public static Border Chip() => (Border)XamlReader.Load(
        $"<Border {Ns} Background=\"{{ThemeResource SolidBackgroundFillColorSecondaryBrush}}\" " +
        "BorderBrush=\"{ThemeResource CardStrokeColorDefaultBrush}\" BorderThickness=\"0,1,1,0\" />");
}
