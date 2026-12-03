// Dropping files or text on a terminal. Its own file because the rest of
// TerminalView is unsafe code, where C# doesn't allow await.
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.ApplicationModel.DataTransfer;

namespace Ghostty;

internal sealed partial class TerminalView
{
    // -----------------------------------------------------------------------
    // Drag and drop: files become their paths, text is pasted as is. Either
    // way it's untrusted, so it goes through paste protection.

    private void OnDragOver(object sender, DragEventArgs e)
    {
        var data = e.DataView;
        if (Surface == 0 || !(data.Contains(StandardDataFormats.StorageItems) || data.Contains(StandardDataFormats.Text)))
            return;
        e.AcceptedOperation = DataPackageOperation.Copy;
        e.DragUIOverride.Caption = data.Contains(StandardDataFormats.StorageItems) ? "Insert path" : "Insert text";
        e.DragUIOverride.IsGlyphVisible = false;
    }

    private async void OnDrop(object sender, DragEventArgs e)
    {
        var data = e.DataView;
        var deferral = e.GetDeferral();
        string? text = null;
        try
        {
            if (data.Contains(StandardDataFormats.StorageItems))
            {
                var items = await data.GetStorageItemsAsync();
                var paths = items.Select(i => i.Path).Where(p => !string.IsNullOrEmpty(p)).ToList();
                if (paths.Count > 0) text = ShellPaths.Join(paths);
            }
            else if (data.Contains(StandardDataFormats.Text))
            {
                text = await data.GetTextAsync();
            }
        }
        catch (Exception ex)
        {
            Log.Warn($"drop failed: {ex.Message}");
        }
        finally
        {
            deferral.Complete();
        }

        if (string.IsNullOrEmpty(text)) return;
        Focus(FocusState.Pointer);
        PasteText(text);
    }
}
