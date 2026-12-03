using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;

namespace Ghostty;

public partial class App : Application
{
    public App()
    {
        InitializeComponent();
        UnhandledException += (_, e) =>
        {
            Log.Error($"unhandled exception: {e.Exception}");
        };
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        GhosttyRuntime.Initialize(DispatcherQueue.GetForCurrentThread());
        if (!Session.RestoreAtStartup(Environment.GetCommandLineArgs()))
            GhosttyRuntime.NewWindow();
        Updater.CheckAtStartup();
    }
}
