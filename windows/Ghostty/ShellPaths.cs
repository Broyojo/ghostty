// Paths typed into a shell: dropped files, and files copied in Explorer
// and pasted. Like the macOS app's Ghostty.Shell.escape, but for Windows
// shells: a path with spaces or special characters goes in double quotes,
// as Windows Terminal does, which both cmd and PowerShell accept.
namespace Ghostty;

internal static class ShellPaths
{
    // Characters cmd or PowerShell would treat specially outside quotes.
    private const string Special = " \t&()[]{}^=;!'+,`~$@#%|<>";

    public static string Quote(string path) =>
        path.IndexOfAny(Special.ToCharArray()) >= 0 ? $"\"{path}\"" : path;

    /// <summary>Several paths, separated by spaces.</summary>
    public static string Join(IEnumerable<string> paths) => string.Join(" ", paths.Select(Quote));
}
