// Logging to stderr, the same handle libghostty's logger writes to (set
// GHOSTTY_LOG=stderr and redirect it). Writes the handle directly: a GUI
// subsystem process doesn't get a usable Console.Error.
using System.Runtime.InteropServices;
using System.Text;

namespace Ghostty;

internal static partial class Log
{
    private const int STD_ERROR_HANDLE = -12;
    private static readonly nint Handle = GetStdHandle(STD_ERROR_HANDLE);
    private static readonly Lock Gate = new();

    public static void Info(string message) => Write("info(windows): ", message);

    /// <summary>Log a startup milestone with the time since the process started.</summary>
    public static void Startup(string milestone)
    {
        var since = DateTime.Now - System.Diagnostics.Process.GetCurrentProcess().StartTime;
        Write("info(windows): ", $"startup: {milestone} at {since.TotalMilliseconds:F0}ms");
    }
    public static void Warn(string message) => Write("warning(windows): ", message);
    public static void Error(string message) => Write("error(windows): ", message);

    private static unsafe void Write(string prefix, string message)
    {
        if (Handle == 0 || Handle == -1) return;
        var bytes = Encoding.UTF8.GetBytes(prefix + message + "\n");
        lock (Gate)
        {
            fixed (byte* p = bytes) WriteFile(Handle, p, (uint)bytes.Length, out _, 0);
        }
    }

    [LibraryImport("kernel32.dll")]
    private static partial nint GetStdHandle(int nStdHandle);

    [LibraryImport("kernel32.dll")]
    private static unsafe partial int WriteFile(nint hFile, byte* buffer, uint count, out uint written, nint overlapped);
}
