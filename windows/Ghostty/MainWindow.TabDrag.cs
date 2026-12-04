// Dragging tabs like Windows Terminal: drop a tab outside the tab strip to
// open it in a new window, or on another Ghostty window's tab strip to move
// it there. The terminals move as they are, processes and all.
using Ghostty.Interop;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.ApplicationModel.DataTransfer;
using Windows.Foundation;
using Windows.Graphics;

namespace Ghostty;

public sealed partial class MainWindow
{
    /// <summary>The drag data format for a tab (drags only go between this process's windows).</summary>
    private const string TabFormat = "Ghostty.Tab";

    /// <summary>The tab being dragged, and the window it's from.</summary>
    private static (MainWindow Window, SplitPanel Panel)? _draggedTab;

    private void SetUpTabDragging()
    {
        if (IsQuick) return;
        Tabs.CanDragTabs = true;
        Tabs.AllowDropTabs = true;
        Tabs.TabDragStarting += OnTabDragStarting;
        Tabs.TabDragCompleted += (_, _) => _draggedTab = null;
        Tabs.TabDroppedOutside += OnTabDroppedOutside;
        Tabs.TabStripDragOver += OnTabStripDragOver;
        Tabs.TabStripDrop += OnTabStripDrop;
        Tabs.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler(OnTabStripPointerPressed), true);
    }

    private void OnTabDragStarting(TabView sender, TabViewTabDragStartingEventArgs args)
    {
        // TabDragStarting's Tab isn't always the tab being dragged (with
        // TabItems rather than an ItemsSource it can name the first tab), so
        // use the tab that was pressed.
        var tab = _pressedTab != null && Tabs.TabItems.Contains(_pressedTab) ? _pressedTab : args.Tab;
        if (tab?.Tag is not SplitPanel panel)
        {
            args.Cancel = true;
            return;
        }
        args.Data.SetData(TabFormat, "tab");
        args.Data.RequestedOperation = DataPackageOperation.Move;
        _draggedTab = (this, panel);
        _tornTab = panel;
    }

    /// <summary>The tab dragged from this window, for TabDroppedOutside (raised after TabDragCompleted).</summary>
    private SplitPanel? _tornTab;

    /// <summary>The tab the pointer last went down on: the one a drag is of.</summary>
    private TabViewItem? _pressedTab;

    private void OnTabStripPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        for (var o = e.OriginalSource as DependencyObject; o != null; o = VisualTreeHelper.GetParent(o))
        {
            if (o is TabViewItem item)
            {
                _pressedTab = item;
                return;
            }
        }
    }

    /// <summary>A tab from another window over this one's tab strip: it can be dropped here.</summary>
    private void OnTabStripDragOver(object sender, DragEventArgs e)
    {
        if (_draggedTab is { } d && !ReferenceEquals(d.Window, this) && e.DataView.Contains(TabFormat))
            e.AcceptedOperation = DataPackageOperation.Move;
    }

    private void OnTabStripDrop(object sender, DragEventArgs e)
    {
        if (_draggedTab is not { } d || ReferenceEquals(d.Window, this) || !e.DataView.Contains(TabFormat))
            return;
        _draggedTab = null;
        int index = DropIndex(e.GetPosition(Tabs));
        // After the drag finishes: the source window's tab strip is still
        // in the middle of it.
        DispatcherQueue.TryEnqueue(() =>
        {
            if (d.Window.IsClosed || !d.Window.HasTab(d.Panel)) return;
            d.Window.DetachTab(d.Panel);
            InsertTab(d.Panel, index);
            Activate();
            d.Panel.FocusTerminal();
        });
    }

    /// <summary>Where a tab dropped at a point goes: before the first tab whose middle is right of it.</summary>
    private int DropIndex(Point at)
    {
        int i = 0;
        foreach (var item in Tabs.TabItems.OfType<TabViewItem>())
        {
            var left = item.TransformToVisual(Tabs).TransformPoint(new Point(0, 0)).X;
            if (at.X < left + item.ActualWidth / 2) return i;
            i++;
        }
        return i;
    }

    /// <summary>Dropped where no tab strip took it: open it in a new window there.</summary>
    private void OnTabDroppedOutside(TabView sender, TabViewTabDroppedOutsideEventArgs args)
    {
        var panel = _tornTab ?? args.Tab?.Tag as SplitPanel;
        _tornTab = null;
        if (panel == null || !HasTab(panel)) return;
        Win32.GetCursorPos(out var cursor);

        // The only tab: there's nothing to tear off; move the window there.
        if (Tabs.TabItems.Count <= 1)
        {
            AppWindow.Move(new PointInt32(cursor.X - 100, cursor.Y - 20));
            return;
        }

        var size = AppWindow.Size;
        DispatcherQueue.TryEnqueue(() =>
        {
            if (IsClosed || !HasTab(panel)) return;
            DetachTab(panel);
            var window = GhosttyRuntime.NewWindow(tabs: false);
            window.AppWindow.MoveAndResize(new RectInt32(cursor.X - 100, cursor.Y - 20, size.Width, size.Height));
            window.InsertTab(panel, 0);
            panel.FocusTerminal();
        });
    }
}
