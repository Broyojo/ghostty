// Quitting, kept out of the unsafe part of GhosttyRuntime because `await`
// isn't allowed in an unsafe context.
using Ghostty.Interop;

namespace Ghostty;

internal static partial class GhosttyRuntime
{
    /// <summary>The quit action: ask if processes are running, save the session, then quit.</summary>
    private static async void RequestQuit(MainWindow? from)
    {
        if (_quitting) return;
        if (App != 0 && Native.ghostty_app_needs_confirm_quit(App) != 0)
        {
            var asker = from ?? Windows.LastOrDefault();
            if (asker != null && !await asker.ConfirmQuitAsync()) return;
        }
        Session.SaveOnQuit(Windows);
        Quit();
    }
}
