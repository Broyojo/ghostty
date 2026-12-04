// A Ghostty window: a tab strip in the title bar and, per tab, a SplitPanel
// of terminals. The panels live in TerminalHost; only the selected one is
// visible.
using Ghostty.Interop;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Ghostty;

public sealed partial class MainWindow : Window
{
    public nint Hwnd { get; }
    private bool _closeConfirmed;
    private readonly CommandPalette _palette = new();
    private static bool _shown;

    /// <summary>The quick terminal's window: borderless, on top, no taskbar button.</summary>
    public bool IsQuick { get; }

    public MainWindow(bool quick = false)
    {
        InitializeComponent();
        IsQuick = quick;
        Hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
        Title = "Ghostty";
        ApplyBackdrop();
        Root.RequestedTheme = GhosttyRuntime.Style.Theme;
        AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "Ghostty.ico"));
        if (quick)
        {
            var presenter = OverlappedPresenter.Create();
            presenter.SetBorderAndTitleBar(false, false);
            presenter.IsAlwaysOnTop = true;
            presenter.IsResizable = false;
            presenter.IsMaximizable = false;
            presenter.IsMinimizable = false;
            AppWindow.SetPresenter(presenter);
            AppWindow.IsShownInSwitchers = false;
            Tabs.Visibility = Visibility.Collapsed;
        }
        else
        {
            ExtendsContentIntoTitleBar = true;
            SetTitleBar(DragRegion);
            StyleCaptionButtons();
            PlaceInitially();
        }
        // With window-theme = system, follow Windows' light/dark switch.
        Root.ActualThemeChanged += (_, _) => { if (!IsQuick) StyleCaptionButtons(); };
        Grid.SetRow(_palette, 1);
        Root.Children.Add(_palette);
        AppWindow.Closing += OnClosing;
        SetUpTabDragging();
        ShellMenuButton.Click += (_, _) => ShowShellMenu();
        Activated += OnActivated;
        // Minimized or hidden windows' terminals stop rendering, like the
        // macOS app does for occluded windows.
        VisibilityChanged += (_, e) =>
        {
            foreach (var v in Views) v.SetWindowVisible(e.Visible);
        };
        Closed += (_, _) =>
        {
            IsClosed = true;
            CloseAllTabs();
        };
        Activated += (_, _) => { if (!_shown) { _shown = true; Log.Startup("window shown"); } };
    }

    internal IEnumerable<SplitPanel> Panels =>
        Tabs.TabItems.OfType<TabViewItem>().Select(t => t.Tag).OfType<SplitPanel>();

    internal IEnumerable<TerminalView> Views => Panels.SelectMany(p => p.Views);

    private SplitPanel? SelectedPanel => (Tabs.SelectedItem as TabViewItem)?.Tag as SplitPanel;

    private TabViewItem? ItemFor(SplitPanel panel) =>
        Tabs.TabItems.OfType<TabViewItem>().FirstOrDefault(t => ReferenceEquals(t.Tag, panel));

    internal TerminalView NewView(nint inheritFrom, SurfaceContext context, string? command = null) =>
        new(inheritFrom, context) { Window = this, Command = command };

    /// <summary>A terminal for a restored session: its shell, in its directory, not taking focus.</summary>
    internal TerminalView RestoredView(SurfaceContext context, string? workingDirectory, string? command) =>
        new(0, context) { Window = this, WorkingDirectory = workingDirectory, Command = command, FocusOnLoad = false };

    /// <summary>The shell menu: a new tab with any detected shell, plus config and the palette.</summary>
    private void ShowShellMenu()
    {
        var menu = new MenuFlyout { Placement = Microsoft.UI.Xaml.Controls.Primitives.FlyoutPlacementMode.BottomEdgeAlignedLeft };
        foreach (var shell in Shells.Detect())
        {
            var item = new MenuFlyoutItem { Text = shell.Name };
            item.Click += (_, _) => AddTab(shell);
            menu.Items.Add(item);
        }
        menu.Items.Add(new MenuFlyoutSeparator());

        var config = new MenuFlyoutItem { Text = "Open Config", Icon = new FontIcon { Glyph = "\uE713" } };
        config.Click += (_, _) => { if (SelectedPanel?.Focused is { } v) Native.BindingAction(v.Surface, "open_config"); };
        menu.Items.Add(config);
        var palette = new MenuFlyoutItem { Text = "Command Palette", Icon = new FontIcon { Glyph = "\uE721" } };
        palette.Click += (_, _) => { if (SelectedPanel?.Focused is { } v) ToggleCommandPalette(v); };
        menu.Items.Add(palette);

        menu.Closed += (_, _) => FocusCurrentTerminal();
        menu.ShowAt(ShellMenuButton);
    }

    /// <summary>A new tab running the given shell (the shell menu).</summary>
    internal void AddTab(ShellProfile shell)
    {
        var from = SelectedPanel?.Focused?.Surface ?? 0;
        AddTab(NewView(from, from != 0 ? SurfaceContext.Tab : SurfaceContext.Window, shell.Command));
    }

    internal int SelectedTabIndex
    {
        get => Tabs.SelectedIndex;
        // SelectedItem, not SelectedIndex: before the TabView has loaded, the
        // item AddTab selected would win over an index.
        set { if (value >= 0 && value < Tabs.TabItems.Count) Tabs.SelectedItem = Tabs.TabItems[value]; }
    }

    // -----------------------------------------------------------------------
    // Tabs

    internal void AddTab(nint inheritFrom)
    {
        var context = inheritFrom != 0 ? SurfaceContext.Tab : SurfaceContext.Window;
        AddTab(NewView(inheritFrom, context));
    }

    /// <summary>The window has closed for good.</summary>
    public bool IsClosed { get; private set; }

    /// <summary>Add a tab with the given terminal; returns its split panel.</summary>
    internal SplitPanel AddTab(TerminalView first)
    {
        var panel = new SplitPanel(this, first);
        AttachPanel(panel, -1);
        return panel;
    }

    /// <summary>Put a tab (back) into this window at an index (undo, moving tabs).</summary>
    internal void InsertTab(SplitPanel panel, int index)
    {
        panel.MoveToWindow(this);
        AttachPanel(panel, index);
    }

    internal bool HasTab(SplitPanel panel) => ItemFor(panel) != null;

    private void AttachPanel(SplitPanel panel, int index)
    {
        panel.Visibility = Visibility.Collapsed;
        var item = new TabViewItem { Header = panel.Title, Tag = panel };
        // Clicking a tab focuses its header; hand focus back to the terminal.
        item.GotFocus += (_, _) =>
        {
            if (item.FocusState == FocusState.Pointer && ReferenceEquals(SelectedPanel, panel))
                panel.FocusTerminal();
        };
        panel.TitleChanged += (_, _) =>
        {
            item.Header = panel.Title;
            ToolTipService.SetToolTip(item, panel.Title);
            if (ReferenceEquals(SelectedPanel, panel)) Title = panel.Title;
        };
        TerminalHost.Children.Add(panel);
        if (index < 0 || index > Tabs.TabItems.Count) Tabs.TabItems.Add(item);
        else Tabs.TabItems.Insert(index, item);
        Tabs.SelectedItem = item;
        UpdateTabStrip();
        // A TabView that has never been shown (the quick terminal's, while
        // it has one tab) doesn't raise SelectionChanged.
        ShowSelected();
    }

    /// <summary>
    /// Take a tab out of this window without closing its terminals (they
    /// stop rendering). Returns where it was. A window left empty closes.
    /// </summary>
    internal int DetachTab(SplitPanel panel)
    {
        var item = ItemFor(panel);
        int index = item != null ? Tabs.TabItems.IndexOf(item) : -1;
        foreach (var v in panel.Views) v.SetVisible(false);
        TerminalHost.Children.Remove(panel);
        if (item != null) Tabs.TabItems.Remove(item);
        UpdateTabStrip();
        if (Tabs.TabItems.Count == 0) CloseForGood();
        return index;
    }

    /// <summary>Close a tab so that it can be undone for a while (see Undo).</summary>
    internal void CloseTabUndoably(SplitPanel panel)
    {
        int index = DetachTab(panel);
        Undo.Push(new Undo.TabEntry(this, panel, index));
    }

    /// <summary>
    /// Close one terminal so that it can be undone: its split, or its tab
    /// if it's the last one there. A terminal whose process has exited
    /// just closes.
    /// </summary>
    internal void CloseSurfaceUndoably(TerminalView view)
    {
        var panel = view.Panel;
        if (panel == null || view.Surface == 0 || Native.ghostty_surface_process_exited(view.Surface) != 0)
        {
            CloseSurface(view);
            return;
        }
        if (panel.Views.Count() == 1)
        {
            CloseTabUndoably(panel);
            return;
        }
        var removed = panel.Remove(view);
        view.SetVisible(false);
        if (removed != null) Undo.Push(new Undo.SplitEntry(panel, view, removed));
        else view.Close();
    }

    /// <summary>The quick terminal only shows its tab strip once there's more than one tab.</summary>
    private void UpdateTabStrip()
    {
        if (IsQuick) Tabs.Visibility = Tabs.TabItems.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>close_surface: with confirm, ask first (a process is still running).</summary>
    internal async void RequestCloseSurface(TerminalView view, bool confirm)
    {
        if (confirm && !await ConfirmAsync(
                "Close Terminal?",
                "The terminal still has a running process. If you close the terminal the process will be killed.",
                "Close"))
            return;
        CloseSurfaceUndoably(view);
    }

    /// <summary>Close one terminal for good: its split, or its tab if it's the last one there.</summary>
    internal void CloseSurface(TerminalView view)
    {
        var panel = view.Panel;
        view.Close();
        if (panel == null) return;
        panel.Remove(view);
        if (panel.IsEmpty) RemoveTab(panel);
    }

    private void RemoveTab(SplitPanel panel)
    {
        foreach (var v in panel.Views.ToList()) v.Close();
        TerminalHost.Children.Remove(panel);
        var item = ItemFor(panel);
        if (item != null) Tabs.TabItems.Remove(item);
        UpdateTabStrip();
        if (Tabs.TabItems.Count == 0) CloseForGood();
    }

    /// <summary>close_tab: close tabs, asking first if any has a running process.</summary>
    internal async void CloseTabs(TerminalView view, CloseTabMode mode)
    {
        var panels = Panels.ToList();
        int index = view.Panel == null ? -1 : panels.IndexOf(view.Panel);
        if (index < 0) return;
        var toClose = mode switch
        {
            CloseTabMode.Other => panels.Where((_, i) => i != index),
            CloseTabMode.Right => panels.Skip(index + 1),
            _ => new[] { panels[index] },
        };
        var closing = toClose.ToList();
        if (closing.Count == 0) return;

        bool running = closing.Any(p => p.Views.Any(NeedsConfirm));
        if (running)
        {
            bool one = closing.Count == 1;
            if (!await ConfirmAsync(
                    one ? "Close Tab?" : "Close Tabs?",
                    one
                        ? "The terminal still has a running process. If you close the tab the process will be killed."
                        : "A terminal still has a running process. If you close these tabs the process will be killed.",
                    "Close"))
                return;
        }
        foreach (var p in closing) CloseTabUndoably(p);
    }

    private static bool NeedsConfirm(TerminalView v) =>
        v.Surface != 0 && Native.ghostty_surface_needs_confirm_quit(v.Surface) != 0;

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
        AddTab(SelectedPanel?.Focused?.Surface ?? 0);

    private async void OnTabCloseRequested(TabView sender, TabViewTabCloseRequestedEventArgs args)
    {
        if (args.Tab.Tag is not SplitPanel panel) return;
        if (panel.Views.Any(NeedsConfirm) && !await ConfirmAsync(
                "Close Tab?",
                "The terminal still has a running process. If you close the tab the process will be killed.",
                "Close"))
            return;
        CloseTabUndoably(panel);
    }

    private void OnSelectionChanged(object sender, SelectionChangedEventArgs e) => ShowSelected();

    /// <summary>Show the selected tab's terminals and hide the rest.</summary>
    private void ShowSelected()
    {
        var selected = SelectedPanel;
        foreach (var p in Panels) p.SetActive(ReferenceEquals(p, selected));
        if (selected == null) return;
        Title = selected.Title;
        // Focus once the terminal is visible and laid out.
        DispatcherQueue.TryEnqueue(selected.FocusTerminal);
    }

    /// <summary>toggle_command_palette</summary>
    internal void ToggleCommandPalette(TerminalView from)
    {
        if (_palette.IsOpen) _palette.Close();
        else _palette.Open(from);
    }

    /// <summary>Focus the selected tab's terminal.</summary>
    internal void FocusCurrentTerminal() => DispatcherQueue.TryEnqueue(() => SelectedPanel?.FocusTerminal());

    /// <summary>Bring a terminal to the front: its window, its tab, then focus.</summary>
    internal void FocusTerminal(TerminalView view)
    {
        Activate();
        if (view.Panel != null && ItemFor(view.Panel) is { } item) Tabs.SelectedItem = item;
        DispatcherQueue.TryEnqueue(() => view.Focus(FocusState.Programmatic));
    }

    /// <summary>move_tab: move this terminal's tab by some positions, wrapping around.</summary>
    internal void MoveTab(TerminalView view, int amount)
    {
        if (view.Panel == null || ItemFor(view.Panel) is not { } item) return;
        int count = Tabs.TabItems.Count;
        int from = Tabs.TabItems.IndexOf(item);
        int to = ((from + amount) % count + count) % count;
        if (to == from) return;
        Tabs.TabItems.RemoveAt(from);
        Tabs.TabItems.Insert(to, item);
        Tabs.SelectedItem = item;
    }

    /// <summary>prompt_surface_title / prompt_tab_title: ask for a new title.</summary>
    internal async Task PromptTitleAsync(TerminalView view, PromptTitle kind)
    {
        var box = new TextBox { Text = view.Title, AcceptsReturn = false };
        box.SelectAll();
        var dialog = new ContentDialog
        {
            XamlRoot = Content.XamlRoot,
            RequestedTheme = Root.ActualTheme,
            Title = kind == PromptTitle.Surface ? "Change Terminal Title" : "Change Tab Title",
            Content = box,
            PrimaryButtonText = "OK",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
        };
        bool applied = false;
        // Enter in the box confirms.
        box.KeyDown += (_, e) =>
        {
            if (e.Key == Windows.System.VirtualKey.Enter)
            {
                dialog.Hide();
                Apply();
            }
        };
        void Apply()
        {
            if (applied) return;
            applied = true;
            // An empty title goes back to the one the program sets.
            var action = kind == PromptTitle.Surface ? "set_surface_title" : "set_tab_title";
            Native.BindingAction(view.Surface, $"{action}:{box.Text}");
        }
        if (await dialog.ShowAsync() == ContentDialogResult.Primary) Apply();
        view.Focus(FocusState.Programmatic);
    }

    private TerminalView? _progressView;

    /// <summary>Show a terminal's progress report (OSC 9;4) on the taskbar button.</summary>
    internal void SetProgress(TerminalView view, ProgressState state, int percent)
    {
        // The latest report wins; only the terminal that set it can clear it.
        if (state == ProgressState.Remove && !ReferenceEquals(_progressView, view)) return;
        _progressView = state == ProgressState.Remove ? null : view;
        Taskbar.SetProgress(Hwnd, state, percent);
    }

    /// <summary>ring_bell, per bell-features.</summary>
    internal void RingBell(TerminalView view)
    {
        Native.ConfigGet(GhosttyRuntime.Config, "bell-features", out uint bits);
        var features = (BellFeatures)bits;
        bool foreground = Win32.GetForegroundWindow() == Hwnd;
        if (features.HasFlag(BellFeatures.System)) Win32.MessageBeep(Win32.MB_OK);
        if (features.HasFlag(BellFeatures.Attention) && !foreground) Win32.FlashUntilForeground(Hwnd);
        if (features.HasFlag(BellFeatures.Title) && !(foreground && view.FocusState != FocusState.Unfocused))
            view.SetBell(true);
    }

    /// <summary>Re-apply config-driven styling after a config change.</summary>
    /// <summary>
    /// The backdrop for the config. With an unblurred, see-through window
    /// the tab strip would be invisible, so it gets the terminal's
    /// background color at the same opacity, like the macOS title bar.
    /// </summary>
    private void ApplyBackdrop()
    {
        var config = GhosttyRuntime.Config;
        var backdrop = Backdrops.ForConfig(config);
        SystemBackdrop = backdrop;
        if (backdrop is TransparentBackdrop &&
            Native.ConfigGet(config, "background", out ConfigColor bg) &&
            Native.ConfigGet(config, "background-opacity", out double opacity))
        {
            byte alpha = (byte)Math.Round(Math.Clamp(opacity, 0, 1) * 255);
            Tabs.Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(Windows.UI.Color.FromArgb(alpha, bg.R, bg.G, bg.B));
        }
        else
        {
            Tabs.ClearValue(Control.BackgroundProperty);
        }
    }

    internal void ApplyStyle()
    {
        ApplyBackdrop();
        Root.RequestedTheme = GhosttyRuntime.Style.Theme;
        if (!IsQuick) StyleCaptionButtons();
        foreach (var p in Panels) p.ApplyStyle();
    }

    // -----------------------------------------------------------------------
    // Splits

    /// <summary>A split runs the same shell as the terminal it splits, like Windows Terminal.</summary>
    internal void NewSplit(TerminalView from, SplitDirection direction) =>
        from.Panel?.Split(from, NewView(from.Surface, SurfaceContext.Split, from.Command), direction);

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
        bool dark = Root.ActualTheme == ElementTheme.Dark;
        var fg = dark ? Microsoft.UI.Colors.White : Microsoft.UI.Colors.Black;
        byte ink = dark ? (byte)0xff : (byte)0x00;
        bar.ButtonBackgroundColor = Microsoft.UI.Colors.Transparent;
        bar.ButtonInactiveBackgroundColor = Microsoft.UI.Colors.Transparent;
        bar.ButtonForegroundColor = fg;
        bar.ButtonInactiveForegroundColor = Windows.UI.Color.FromArgb(0xff, 0x99, 0x99, 0x99);
        bar.ButtonHoverBackgroundColor = Windows.UI.Color.FromArgb(0x1f, ink, ink, ink);
        bar.ButtonHoverForegroundColor = fg;
        bar.ButtonPressedBackgroundColor = Windows.UI.Color.FromArgb(0x33, ink, ink, ink);
        bar.ButtonPressedForegroundColor = fg;
    }

    /// <summary>Size the window to a comfortable default that fits the work area, centered.</summary>
    private void PlaceInitially()
    {
        double scale = Win32.GetDpiForWindow(Hwnd) / 96.0;
        var work = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary).WorkArea;
        int w = Math.Min((int)(1100 * scale), work.Width * 9 / 10);
        int h = Math.Min((int)(700 * scale), work.Height * 9 / 10);
        int x = work.X + (work.Width - w) / 2, y = work.Y + (work.Height - h) / 2;

        // Cascade from the newest window, like macOS, starting over at the
        // top left when the next step wouldn't fit.
        if (GhosttyRuntime.Windows.LastOrDefault(win => !ReferenceEquals(win, this)) is { } last)
        {
            int step = (int)(32 * scale);
            var pos = last.AppWindow.Position;
            x = pos.X + step;
            y = pos.Y + step;
            if (x + w > work.X + work.Width || y + h > work.Y + work.Height)
            {
                x = work.X + step;
                y = work.Y + step;
            }
        }
        AppWindow.MoveAndResize(new Windows.Graphics.RectInt32(x, y, w, h));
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

    private bool _forGood;

    /// <summary>Close for real: no confirmation, no undo.</summary>
    internal void CloseForGood()
    {
        if (_forGood) return;
        _forGood = true;
        _closeConfirmed = true;
        // If it's the last window, the app quits with it.
        GhosttyRuntime.WindowClosing(this);
        Close();
    }

    /// <summary>Show a window hidden for undo again.</summary>
    internal void Reopen()
    {
        _closeConfirmed = false;
        if (!GhosttyRuntime.Windows.Contains(this)) GhosttyRuntime.Windows.Add(this);
        AppWindow.Show();
        Activate();
        FocusCurrentTerminal();
    }

    /// <summary>
    /// The title bar's close button, Alt+F4 and the system menu: handled
    /// like close_window. (Closing from code with Close() raises no
    /// Closing event, so close_window goes to RequestClose directly.)
    /// </summary>
    private void OnClosing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        if (_forGood) return;
        args.Cancel = true;
        RequestClose();
    }

    /// <summary>
    /// Close this window as the user asked: confirm if processes are
    /// running; then, with other windows open, keep this one hidden (its
    /// terminals running) so that closing it can be undone. Closing the
    /// last window quits, so that one really closes.
    /// </summary>
    internal async void RequestClose()
    {
        if (_forGood || !AppWindow.IsVisible) return;

        if (!_closeConfirmed && Views.Any(NeedsConfirm) && !await ConfirmAsync(
                "Close Window?",
                "All terminal sessions in this window will be terminated.",
                "Close"))
            return;

        if (!IsQuick && GhosttyRuntime.Windows.Any(w => !ReferenceEquals(w, this) && !w.IsQuick))
        {
            _closeConfirmed = false;
            AppWindow.Hide();
            GhosttyRuntime.Windows.Remove(this);
            GhosttyRuntime.ActivateLastWindow();
            Undo.Push(new Undo.WindowEntry(this));
            return;
        }

        CloseForGood();
    }

    /// <summary>
    /// When the window is activated by a click on the title bar (the tab
    /// strip's empty part), XAML focuses the tab strip's scroller, or
    /// nothing, and typing doesn't reach the terminal. Then focus the
    /// terminal, as if the click had been in it. Real controls (the command
    /// palette's or search bar's text box, a dialog's buttons) keep focus.
    /// </summary>
    private void OnActivated(object sender, WindowActivatedEventArgs e)
    {
        if (e.WindowActivationState == WindowActivationState.Deactivated) return;
        DispatcherQueue.TryEnqueue(() =>
        {
            if (Content?.XamlRoot is not { } root) return;
            var focused = Microsoft.UI.Xaml.Input.FocusManager.GetFocusedElement(root);
            if (focused is null or Grid or ScrollViewer or TabView or TabViewItem)
                SelectedPanel?.FocusTerminal();
        });
    }

    private InfoBar? _banner;
    private Border? _bannerCard;

    /// <summary>Show a message bar at the top of the terminals (updates).</summary>
    internal void ShowBanner(UpdateBanner banner)
    {
        if (_banner == null)
        {
            // On a card like the find bar's, so the terminal doesn't show
            // through the bar's translucent background.
            _banner = new InfoBar { IsClosable = true, BorderThickness = new Thickness(0) };
            _bannerCard = Themed.Card();
            _bannerCard.Child = _banner;
            _bannerCard.VerticalAlignment = VerticalAlignment.Top;
            _bannerCard.Margin = new Thickness(8);
            _bannerCard.Shadow = new Microsoft.UI.Xaml.Media.ThemeShadow();
            _bannerCard.Translation = new System.Numerics.Vector3(0, 0, 16);
            Grid.SetRow(_bannerCard, 1);
            Root.Children.Add(_bannerCard);
            _banner.Closed += (_, _) =>
            {
                _bannerCard.Visibility = Visibility.Collapsed;
                FocusCurrentTerminal();
            };
        }
        _bannerCard!.Visibility = Visibility.Visible;
        _banner.Title = banner.Title;
        _banner.Message = banner.Message;
        _banner.Severity = InfoBarSeverity.Informational;
        if (banner.Action is { } action)
        {
            var button = new Button { Content = action.Label };
            button.Click += async (_, _) =>
            {
                button.IsEnabled = false;
                try { await action.Run(); }
                catch (Exception e) { _banner.Message = e.Message; button.IsEnabled = true; }
            };
            _banner.ActionButton = button;
        }
        else
        {
            _banner.ActionButton = null;
        }
        _banner.IsOpen = true;
    }

    /// <summary>Ask before quitting with processes running (the quit action).</summary>
    internal Task<bool> ConfirmQuitAsync() => ConfirmAsync(
        "Quit Ghostty?",
        "All terminal sessions will be terminated.",
        "Quit");

    private bool _dialogOpen;

    /// <summary>Ask to confirm. Only one dialog can be open at a time; asking again while one is up says no.</summary>
    private async Task<bool> ConfirmAsync(string title, string message, string verb)
    {
        if (_dialogOpen) return false;
        _dialogOpen = true;
        try
        {
            return await ShowConfirmAsync(title, message, verb);
        }
        finally
        {
            _dialogOpen = false;
        }
    }

    private async Task<bool> ShowConfirmAsync(string title, string message, string verb)
    {
        var dialog = new ContentDialog
        {
            XamlRoot = Content.XamlRoot,
            RequestedTheme = Root.ActualTheme,
            Title = title,
            Content = message,
            PrimaryButtonText = verb,
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close,
        };
        return await dialog.ShowAsync() == ContentDialogResult.Primary;
    }
}
