// A Ghostty window: a tab strip in the title bar and one TerminalView per
// tab. The views live in TerminalHost; only the selected one is visible.
using Ghostty.Interop;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Ghostty;

public sealed partial class MainWindow : Window
{
    public nint Hwnd { get; }
    private bool _closeConfirmed;

    public MainWindow()
    {
        InitializeComponent();
        Hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
        Title = "Ghostty";
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(DragRegion);
        StyleCaptionButtons();
        PlaceInitially();
        AppWindow.Closing += OnClosing;
        Closed += (_, _) => CloseAllTabs();
    }

    internal IEnumerable<TerminalView> Views =>
        Tabs.TabItems.OfType<TabViewItem>().Select(t => t.Tag).OfType<TerminalView>();

    private TerminalView? SelectedView => (Tabs.SelectedItem as TabViewItem)?.Tag as TerminalView;

    private TabViewItem? ItemFor(TerminalView view) =>
        Tabs.TabItems.OfType<TabViewItem>().FirstOrDefault(t => ReferenceEquals(t.Tag, view));

    // -----------------------------------------------------------------------
    // Tabs

    internal void AddTab(nint inheritFrom)
    {
        var view = new TerminalView(inheritFrom) { Window = this, Visibility = Visibility.Collapsed };
        var item = new TabViewItem { Header = "Ghostty", Tag = view };
        // Clicking a tab focuses its header; hand focus back to the terminal.
        item.GotFocus += (_, e) =>
        {
            if (item.FocusState == FocusState.Pointer && ReferenceEquals(SelectedView, view))
                view.Focus(FocusState.Programmatic);
        };
        TerminalHost.Children.Add(view);
        view.TitleChanged += (_, _) =>
        {
            item.Header = view.Title;
            ToolTipService.SetToolTip(item, view.Title);
            if (ReferenceEquals(SelectedView, view)) Title = view.Title;
        };
        Tabs.TabItems.Add(item);
        Tabs.SelectedItem = item;
    }

    internal void RemoveTab(TerminalView view)
    {
        var item = ItemFor(view);
        view.Close();
        TerminalHost.Children.Remove(view);
        if (item != null) Tabs.TabItems.Remove(item);
        if (Tabs.TabItems.Count == 0)
        {
            _closeConfirmed = true;
            Close();
        }
    }

    internal void CloseTabs(TerminalView view, CloseTabMode mode)
    {
        var views = Views.ToList();
        int index = views.IndexOf(view);
        var toClose = mode switch
        {
            CloseTabMode.Other => views.Where(v => !ReferenceEquals(v, view)),
            CloseTabMode.Right => views.Skip(index + 1),
            _ => new[] { view },
        };
        foreach (var v in toClose.ToList()) RemoveTab(v);
    }

    internal void CloseAllTabs()
    {
        foreach (var v in Views.ToList()) v.Close();
    }

    internal void GotoTab(int target)
    {
        int count = Tabs.TabItems.Count;
        if (count == 0) return;
        int current = Tabs.SelectedIndex;
        int next = (Interop.GotoTab)target switch
        {
            Interop.GotoTab.Previous => (current - 1 + count) % count,
            Interop.GotoTab.Next => (current + 1) % count,
            Interop.GotoTab.Last => count - 1,
            // goto_tab:N is 1-based.
            _ => Math.Clamp(target - 1, 0, count - 1),
        };
        Tabs.SelectedIndex = next;
    }

    private void OnAddTabClick(TabView sender, object args) =>
        AddTab(SelectedView?.Surface ?? 0);

    private async void OnTabCloseRequested(TabView sender, TabViewTabCloseRequestedEventArgs args)
    {
        if (args.Tab.Tag is not TerminalView view) return;
        if (view.Surface != 0 && Native.ghostty_surface_needs_confirm_quit(view.Surface) != 0 &&
            !await ConfirmAsync("Close this tab?", "A process is still running in this tab.", "Close"))
            return;
        RemoveTab(view);
    }

    private void OnSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        var selected = SelectedView;
        foreach (var v in Views) v.SetVisible(ReferenceEquals(v, selected));
        if (selected == null) return;
        Title = selected.Title;
        // Focus once the view is visible and laid out.
        DispatcherQueue.TryEnqueue(() => selected.Focus(FocusState.Programmatic));
    }

    // -----------------------------------------------------------------------
    // Window state

    /// <summary>
    /// The system draws the caption buttons over our content. Match them to
    /// the dark tab strip and make the title bar as tall as the tabs.
    /// </summary>
    private void StyleCaptionButtons()
    {
        var bar = AppWindow.TitleBar;
        bar.PreferredHeightOption = TitleBarHeightOption.Tall;
        bar.ButtonBackgroundColor = Microsoft.UI.Colors.Transparent;
        bar.ButtonInactiveBackgroundColor = Microsoft.UI.Colors.Transparent;
        bar.ButtonForegroundColor = Microsoft.UI.Colors.White;
        bar.ButtonInactiveForegroundColor = Windows.UI.Color.FromArgb(0xff, 0x99, 0x99, 0x99);
        bar.ButtonHoverBackgroundColor = Windows.UI.Color.FromArgb(0x1f, 0xff, 0xff, 0xff);
        bar.ButtonHoverForegroundColor = Microsoft.UI.Colors.White;
        bar.ButtonPressedBackgroundColor = Windows.UI.Color.FromArgb(0x33, 0xff, 0xff, 0xff);
        bar.ButtonPressedForegroundColor = Microsoft.UI.Colors.White;
    }

    /// <summary>Size the window to a comfortable default that fits the work area, centered.</summary>
    private void PlaceInitially()
    {
        double scale = Win32.GetDpiForWindow(Hwnd) / 96.0;
        var work = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary).WorkArea;
        int w = Math.Min((int)(1100 * scale), work.Width * 9 / 10);
        int h = Math.Min((int)(700 * scale), work.Height * 9 / 10);
        AppWindow.MoveAndResize(new Windows.Graphics.RectInt32(
            work.X + (work.Width - w) / 2, work.Y + (work.Height - h) / 2, w, h));
    }

    internal void ToggleFullscreen()
    {
        AppWindow.SetPresenter(AppWindow.Presenter.Kind == AppWindowPresenterKind.FullScreen
            ? AppWindowPresenterKind.Overlapped
            : AppWindowPresenterKind.FullScreen);
    }

    internal void ToggleMaximize()
    {
        if (AppWindow.Presenter is OverlappedPresenter p)
        {
            if (p.State == OverlappedPresenterState.Maximized) p.Restore();
            else p.Maximize();
        }
    }

    private async void OnClosing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        if (_closeConfirmed) return;
        bool running = Views.Any(v => v.Surface != 0 && Native.ghostty_surface_needs_confirm_quit(v.Surface) != 0);
        if (!running) return;

        args.Cancel = true;
        if (await ConfirmAsync("Close this window?", "Processes are still running in this window.", "Close"))
        {
            _closeConfirmed = true;
            Close();
        }
    }

    private async Task<bool> ConfirmAsync(string title, string message, string verb)
    {
        var dialog = new ContentDialog
        {
            XamlRoot = Content.XamlRoot,
            Title = title,
            Content = message,
            PrimaryButtonText = verb,
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close,
        };
        return await dialog.ShowAsync() == ContentDialogResult.Primary;
    }
}
