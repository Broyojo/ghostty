// The shells to offer in the new-tab menu, like Windows Terminal's profile
// list: PowerShell, Command Prompt, Git Bash when it's installed, and every
// WSL distribution. Ghostty itself has a single `command`; this is only a
// shortcut for opening a tab with another one.
using Microsoft.Win32;

namespace Ghostty;

internal sealed record ShellProfile(string Name, string Command);

internal static class Shells
{
    public static List<ShellProfile> Detect()
    {
        var shells = new List<ShellProfile>();

        if (Find("pwsh.exe", Path.Combine(ProgramFiles, "PowerShell", "7", "pwsh.exe")) is { } pwsh)
            shells.Add(new("PowerShell", Quote(pwsh)));
        shells.Add(new("Windows PowerShell", "powershell.exe"));
        shells.Add(new("Command Prompt", "cmd.exe"));

        string gitBash = Path.Combine(ProgramFiles, "Git", "bin", "bash.exe");
        if (File.Exists(gitBash)) shells.Add(new("Git Bash", $"{Quote(gitBash)} --login -i"));

        foreach (var distro in WslDistributions())
            shells.Add(new(distro, $"wsl.exe -d {Quote(distro)} --cd ~"));

        return shells;
    }

    private static string ProgramFiles => Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);

    /// <summary>A program on PATH (its full path), or the fallback if that exists.</summary>
    private static string? Find(string exe, string fallback)
    {
        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                string path = Path.Combine(dir.Trim(), exe);
                if (File.Exists(path)) return path;
            }
            catch (ArgumentException)
            {
                // A malformed PATH entry.
            }
        }
        return File.Exists(fallback) ? fallback : null;
    }

    private static string Quote(string arg) => arg.Contains(' ') ? $"\"{arg}\"" : arg;

    /// <summary>
    /// Installed WSL distributions, default first, from where WSL records
    /// them (asking wsl.exe would start the WSL service). Docker Desktop's
    /// internal distributions are left out, as Windows Terminal does.
    /// </summary>
    private static IEnumerable<string> WslDistributions()
    {
        var names = new List<string>();
        try
        {
            using var lxss = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Lxss");
            if (lxss == null) return names;
            string? defaultId = lxss.GetValue("DefaultDistribution") as string;
            foreach (var id in lxss.GetSubKeyNames())
            {
                using var key = lxss.OpenSubKey(id);
                if (key?.GetValue("DistributionName") is not string name) continue;
                if (name.StartsWith("docker-desktop", StringComparison.OrdinalIgnoreCase)) continue;
                if (string.Equals(id, defaultId, StringComparison.OrdinalIgnoreCase)) names.Insert(0, name);
                else names.Add(name);
            }
        }
        catch (Exception e)
        {
            Log.Warn($"couldn't list WSL distributions: {e.Message}");
        }
        return names;
    }
}
