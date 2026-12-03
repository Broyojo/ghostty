// Undo and redo closing terminals, tabs and windows (the undo and redo
// actions, Ctrl+Shift+Z and Ctrl+Shift+Y), like the macOS app.
//
// Closing something that can be undone doesn't free it: it's taken out of
// the UI with its processes still running, and only really closed after
// undo-timeout (5 seconds by default). Undo puts it back where it was;
// redo closes it again.
using Ghostty.Interop;
using Microsoft.UI.Dispatching;

namespace Ghostty;

internal static class Undo
{
    /// <summary>Something closed that can be put back.</summary>
    public abstract class Entry
    {
        public DispatcherQueueTimer? Timer;

        /// <summary>Put it back. False if that's no longer possible.</summary>
        public abstract bool Restore();

        /// <summary>Close it for good (the timeout passed).</summary>
        public abstract void Discard();

        /// <summary>For redo: close it again, undoably.</summary>
        public abstract void CloseAgain();
    }

    private static readonly List<Entry> Undos = [];
    private static readonly List<Entry> Redos = [];

    private static TimeSpan Timeout =>
        Native.ConfigGet(GhosttyRuntime.Config, "undo-timeout", out nuint ms)
            ? TimeSpan.FromMilliseconds(ms)
            : TimeSpan.FromSeconds(5);

    /// <summary>Remember something just closed, until the timeout.</summary>
    public static void Push(Entry entry)
    {
        // A new close starts a new history.
        Redos.Clear();

        var timeout = Timeout;
        if (timeout <= TimeSpan.Zero)
        {
            entry.Discard();
            return;
        }

        var timer = DispatcherQueue.GetForCurrentThread().CreateTimer();
        timer.Interval = timeout;
        timer.IsRepeating = false;
        timer.Tick += (_, _) =>
        {
            if (Undos.Remove(entry)) entry.Discard();
            Redos.Remove(entry);
        };
        entry.Timer = timer;
        Undos.Add(entry);
        timer.Start();
    }

    /// <summary>The undo action. False if there was nothing to undo.</summary>
    public static bool UndoLast()
    {
        if (Undos.Count == 0) return false;
        var entry = Undos[^1];
        Undos.RemoveAt(Undos.Count - 1);
        entry.Timer?.Stop();
        if (!entry.Restore())
        {
            entry.Discard();
            return true;
        }
        Redos.Add(entry);
        return true;
    }

    /// <summary>The redo action. False if there was nothing to redo.</summary>
    public static bool RedoLast()
    {
        if (Redos.Count == 0) return false;
        var entry = Redos[^1];
        Redos.RemoveAt(Redos.Count - 1);
        // Closing it again pushes a new undo entry, but keep the redo history.
        var redos = Redos.ToList();
        entry.CloseAgain();
        Redos.Clear();
        Redos.AddRange(redos);
        return true;
    }

    /// <summary>Ghostty is quitting: close everything waiting for undo.</summary>
    public static void DiscardAll()
    {
        foreach (var entry in Undos.ToList())
        {
            entry.Timer?.Stop();
            entry.Discard();
        }
        Undos.Clear();
        Redos.Clear();
    }

    // -----------------------------------------------------------------------
    // What can be closed

    /// <summary>A tab: its split panel, and where it was.</summary>
    public sealed class TabEntry(MainWindow window, SplitPanel panel, int index) : Entry
    {
        public override bool Restore()
        {
            // Back in its window, or a new one if that's gone.
            var target = !window.IsClosed && GhosttyRuntime.Windows.Contains(window)
                ? window
                : GhosttyRuntime.NewWindow(tabs: false);
            target.InsertTab(panel, index);
            return true;
        }

        public override void Discard()
        {
            foreach (var v in panel.Views.ToList()) v.Close();
        }

        public override void CloseAgain()
        {
            if (panel.Window.IsClosed) return;
            panel.Window.CloseTabUndoably(panel);
        }
    }

    /// <summary>A split: the terminal, and its place in its tab.</summary>
    public sealed class SplitEntry(SplitPanel panel, TerminalView view, SplitPanel.RemovedSplit removed) : Entry
    {
        public override bool Restore()
        {
            if (!panel.Window.IsClosed && panel.Window.HasTab(panel) && panel.Restore(view, removed))
                return true;

            // Its tab is gone: bring it back as a tab of its own.
            var window = GhosttyRuntime.Windows.LastOrDefault(w => !w.IsQuick) ?? GhosttyRuntime.NewWindow(tabs: false);
            view.Window = window;
            window.AddTab(view);
            return true;
        }

        public override void Discard() => view.Close();

        public override void CloseAgain() => view.Window?.CloseSurfaceUndoably(view);
    }

    /// <summary>A window (not the last one: closing that quits).</summary>
    public sealed class WindowEntry(MainWindow window) : Entry
    {
        public override bool Restore()
        {
            if (window.IsClosed) return false;
            window.Reopen();
            return true;
        }

        public override void Discard() => window.CloseForGood();

        public override void CloseAgain() => window.RequestClose();
    }
}
