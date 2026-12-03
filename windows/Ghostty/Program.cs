// Entry point. Replaces the XAML-generated Main so the UI thread gets a
// bigger stack: libghostty runs on it (config, surfaces, input), and Zig code
// expects the 8-16 MiB stacks other platforms give a main thread, not the
// 1 MiB Windows default. Debug builds overflow 1 MiB in ghostty_init.
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;

namespace Ghostty;

public static class Program
{
    private const int UiThreadStackSize = 16 * 1024 * 1024;

    public static int Main(string[] args)
    {
        WinRT.ComWrappersSupport.InitializeComWrappers();
        var ui = new Thread(() =>
        {
            Application.Start(p =>
            {
                var context = new DispatcherQueueSynchronizationContext(DispatcherQueue.GetForCurrentThread());
                SynchronizationContext.SetSynchronizationContext(context);
                _ = new App();
            });
        }, UiThreadStackSize)
        {
            Name = "ui",
        };
        ui.SetApartmentState(ApartmentState.STA);
        ui.Start();
        ui.Join();
        return 0;
    }
}
