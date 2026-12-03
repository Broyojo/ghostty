// Updates, for installed builds (Setup.exe, made with Velopack): checked
// against the fork's GitHub Releases, following the same options as the
// macOS app's Sparkle updater.
//
//   auto-update = off | check | download (default check)
//   auto-update-channel = stable | tip (default: the running build's)
//
// A found (or downloaded) update shows a bar at the top of the window; the
// check_for_updates action checks now and says so either way. Portable and
// development builds don't update themselves.
using Ghostty.Interop;
using Velopack;
using Velopack.Sources;

namespace Ghostty;

internal static class Updater
{
    public const string Repository = "https://github.com/Broyojo/ghostty";

    private static UpdateManager? _manager;
    private static UpdateInfo? _ready; // downloaded, waiting for a restart
    private static bool _checking;

    private static UpdateManager? Manager
    {
        get
        {
            if (_manager != null) return _manager;
            try
            {
                // GHOSTTY_UPDATE_SOURCE: a folder of packages, for testing.
                // GitHub pre-releases are included because tip builds are
                // pre-releases; each channel has its own release feed, so
                // stable installs still only see stable releases.
                var source = Environment.GetEnvironmentVariable("GHOSTTY_UPDATE_SOURCE") is { Length: > 0 } local
                    ? (IUpdateSource)new SimpleFileSource(new DirectoryInfo(local))
                    : new GithubSource(Repository, null, prerelease: true);
                // The channel the build was packaged with, unless the
                // config picks one.
                var channel = Native.ConfigGetString(GhosttyRuntime.Config, "auto-update-channel");
                _manager = new UpdateManager(source, new UpdateOptions { ExplicitChannel = channel });
                return _manager.IsInstalled ? _manager : null;
            }
            catch (Exception e)
            {
                Log.Warn($"updates unavailable: {e.Message}");
                return null;
            }
        }
    }

    /// <summary>The installed version, or null for portable and development builds.</summary>
    public static string? CurrentVersion => Manager?.CurrentVersion?.ToString();

    private static string Mode =>
        Native.ConfigGetString(GhosttyRuntime.Config, "auto-update") ?? "check";

    /// <summary>At startup: check in the background, if updates are on.</summary>
    public static void CheckAtStartup()
    {
        if (Mode == "off") return;
        var timer = Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread().CreateTimer();
        timer.Interval = TimeSpan.FromSeconds(10);
        timer.IsRepeating = false;
        timer.Tick += (_, _) => _ = CheckAsync(manual: false);
        timer.Start();
    }

    /// <summary>check_for_updates, or the startup check.</summary>
    public static async Task CheckAsync(bool manual)
    {
        if (_checking) return;
        var manager = Manager;
        if (manager == null)
        {
            if (manual) Show(new UpdateBanner("Updates aren't available", "This copy of Ghostty wasn't installed with Setup.exe, so it can't update itself.", null));
            return;
        }
        if (_ready != null)
        {
            ShowReady(_ready);
            return;
        }

        _checking = true;
        try
        {
            var info = await manager.CheckForUpdatesAsync();
            if (info == null)
            {
                if (manual) Show(new UpdateBanner("Ghostty is up to date", $"Version {manager.CurrentVersion}.", null));
                return;
            }
            string version = info.TargetFullRelease.Version.ToString();
            Log.Info($"update available: {version}");

            if (Mode == "download" || manual)
            {
                await manager.DownloadUpdatesAsync(info);
                _ready = info;
                ShowReady(info);
            }
            else
            {
                Show(new UpdateBanner($"Ghostty {version} is available", "Download it and restart to update.",
                    ("Update", async () =>
                    {
                        await manager.DownloadUpdatesAsync(info);
                        _ready = info;
                        Restart();
                    })));
            }
        }
        catch (Exception e)
        {
            Log.Warn($"update check failed: {e.Message}");
            if (manual) Show(new UpdateBanner("Couldn't check for updates", e.Message, null));
        }
        finally
        {
            _checking = false;
        }
    }

    private static void ShowReady(UpdateInfo info) =>
        Show(new UpdateBanner($"Ghostty {info.TargetFullRelease.Version} is ready", "Restart Ghostty to finish updating.",
            ("Restart", () => { Restart(); return Task.CompletedTask; })));

    /// <summary>Install the downloaded update and start again, saving the session first.</summary>
    private static void Restart()
    {
        var manager = Manager;
        if (manager == null || _ready == null) return;
        Session.SaveForRestart(GhosttyRuntime.Windows);
        manager.WaitExitThenApplyUpdates(_ready.TargetFullRelease, silent: true, restart: true, [Session.RestoreArgument]);
        GhosttyRuntime.Quit();
    }

    private static void Show(UpdateBanner banner)
    {
        var window = GhosttyRuntime.Windows.LastOrDefault(w => !w.IsQuick);
        window?.ShowBanner(banner);
    }
}

/// <summary>A message for the window's info bar, with an optional action button.</summary>
internal sealed record UpdateBanner(string Title, string Message, (string Label, Func<Task> Run)? Action);
