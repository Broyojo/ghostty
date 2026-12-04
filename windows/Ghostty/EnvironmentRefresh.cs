// New terminals see environment variables changed since Ghostty started,
// like Windows Terminal's new tabs: an installer that adds itself to PATH
// works in the next tab, without restarting Ghostty.
//
// Windows keeps the user's and the system's variables in the registry and
// gives processes a copy when they start. libghostty builds each new
// terminal's environment from this process's (live) environment, so before
// a terminal starts, we apply what changed in the registry since we last
// looked. Only changes: variables Ghostty inherited from whatever started it
// (a shell with its own PATH, say) are kept unless the registry changed them.
using Microsoft.Win32;

namespace Ghostty;

internal static class EnvironmentRefresh
{
    private const string SystemKey = @"SYSTEM\CurrentControlSet\Control\Session Manager\Environment";
    private const string UserKey = "Environment";

    // What the registry said last time, by name (case-insensitive, like Windows).
    private static Dictionary<string, string>? _last;

    /// <summary>Apply registry changes since the last call (the first call only takes a snapshot).</summary>
    public static void Apply()
    {
        Dictionary<string, string> now;
        try
        {
            now = Read();
        }
        catch (Exception e)
        {
            Log.Warn($"couldn't read the environment from the registry: {e.Message}");
            return;
        }

        var last = _last;
        _last = now;
        if (last == null) return;

        foreach (var (name, value) in now)
        {
            if (last.TryGetValue(name, out var old) && old == value) continue;
            var current = Environment.GetEnvironmentVariable(name);
            if (old != null && current != null && name.Equals("Path", StringComparison.OrdinalIgnoreCase))
            {
                // Our PATH may have more than the registry's (a parent shell
                // added to it): apply only the entries added and removed.
                Environment.SetEnvironmentVariable(name, MergePath(current, old, value));
            }
            else
            {
                Environment.SetEnvironmentVariable(name, value);
            }
            Log.Info($"environment: {name} changed");
        }

        foreach (var (name, old) in last)
        {
            if (now.ContainsKey(name)) continue;
            // Removed from the registry: remove it here too, unless something
            // else set it to a different value.
            if (Environment.GetEnvironmentVariable(name) == old)
            {
                Environment.SetEnvironmentVariable(name, null);
                Log.Info($"environment: {name} removed");
            }
        }
    }

    /// <summary>
    /// <paramref name="current"/> with the entries removed between the old and
    /// new registry PATHs removed, and the ones added inserted after the entry
    /// that comes before them in the new PATH (or at the end).
    /// </summary>
    internal static string MergePath(string current, string old, string now)
    {
        static List<string> Split(string p) => p.Split(';', StringSplitOptions.RemoveEmptyEntries).ToList();
        var cmp = StringComparer.OrdinalIgnoreCase;
        var oldEntries = new HashSet<string>(Split(old), cmp);
        var nowEntries = Split(now);
        var nowSet = new HashSet<string>(nowEntries, cmp);

        var result = Split(current).Where(e => nowSet.Contains(e) || !oldEntries.Contains(e)).ToList();
        for (int k = 0; k < nowEntries.Count; k++)
        {
            var entry = nowEntries[k];
            if (oldEntries.Contains(entry) || result.Contains(entry, cmp)) continue;
            int at = result.Count;
            for (int j = k - 1; j >= 0; j--)
            {
                int i = result.FindIndex(e => cmp.Equals(e, nowEntries[j]));
                if (i >= 0) { at = i + 1; break; }
            }
            result.Insert(at, entry);
        }
        return string.Join(';', result);
    }

    /// <summary>
    /// The environment a newly started process would get from the registry:
    /// system variables, then the user's (which win, except that the user's
    /// PATH is appended to the system's), with %VARIABLES% expanded.
    /// </summary>
    private static Dictionary<string, string> Read()
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        using (var key = Registry.LocalMachine.OpenSubKey(SystemKey))
            ReadInto(key, result, appendPath: false);
        using (var key = Registry.CurrentUser.OpenSubKey(UserKey))
            ReadInto(key, result, appendPath: true);
        return result;
    }

    private static void ReadInto(RegistryKey? key, Dictionary<string, string> result, bool appendPath)
    {
        if (key == null) return;
        foreach (var name in key.GetValueNames())
        {
            if (name.Length == 0) continue;
            // Read unexpanded, then expand against what we have so far, as
            // Windows does (so the user's PATH can refer to system variables).
            if (key.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames) is not string raw) continue;
            var value = key.GetValueKind(name) == RegistryValueKind.ExpandString ? Expand(raw, result) : raw;
            if (appendPath && name.Equals("Path", StringComparison.OrdinalIgnoreCase)
                && result.TryGetValue(name, out var systemPath) && systemPath.Length > 0)
            {
                value = systemPath.TrimEnd(';') + ";" + value;
            }
            result[name] = value;
        }
    }

    // %NAME% from the variables read so far, then from this process (for the
    // ones Windows sets itself, like SystemRoot and USERPROFILE).
    private static string Expand(string value, Dictionary<string, string> vars)
    {
        var sb = new System.Text.StringBuilder();
        int i = 0;
        while (i < value.Length)
        {
            int start = value.IndexOf('%', i);
            int end = start < 0 ? -1 : value.IndexOf('%', start + 1);
            if (start < 0 || end < 0)
            {
                sb.Append(value, i, value.Length - i);
                break;
            }
            sb.Append(value, i, start - i);
            var name = value[(start + 1)..end];
            var replacement = name.Length == 0 ? null
                : vars.TryGetValue(name, out var v) ? v
                : Environment.GetEnvironmentVariable(name);
            if (replacement != null)
            {
                sb.Append(replacement);
                i = end + 1;
            }
            else
            {
                // Not a variable: keep the first % and look again from the second.
                sb.Append('%');
                i = start + 1;
            }
        }
        return sb.ToString();
    }
}
