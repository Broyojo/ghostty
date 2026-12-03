// Dialogs shown by a TerminalView. Kept out of the unsafe part of the class
// because `await` isn't allowed in an unsafe context.
using Ghostty.Interop;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace Ghostty;

internal sealed partial class TerminalView
{
    public async Task<bool> ConfirmClipboardAsync(ClipboardRequest request, string text)
    {
        var (title, verb) = request switch
        {
            ClipboardRequest.Paste => ("Paste text that may be unsafe?", "Paste"),
            ClipboardRequest.Osc52Read or ClipboardRequest.KittyRead => ("Allow the program to read the clipboard?", "Allow"),
            ClipboardRequest.Osc52Write or ClipboardRequest.KittyWrite => ("Allow the program to write the clipboard?", "Allow"),
            _ => ("Allow clipboard access?", "Allow"),
        };
        var preview = text.Length > 2000 ? text[..2000] + "\n…" : text;
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            RequestedTheme = ActualTheme,
            Title = title,
            Content = new ScrollViewer
            {
                MaxHeight = 300,
                Content = new TextBlock
                {
                    Text = preview,
                    FontFamily = new FontFamily("Cascadia Mono, Consolas"),
                    TextWrapping = TextWrapping.Wrap,
                    IsTextSelectionEnabled = true,
                },
            },
            PrimaryButtonText = verb,
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close,
        };
        var result = await dialog.ShowAsync();
        Focus(FocusState.Programmatic);
        return result == ContentDialogResult.Primary;
    }
}
