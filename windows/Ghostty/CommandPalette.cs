// The command palette (toggle_command_palette): config-defined commands
// (command-palette-entry) plus "Focus:" entries for every terminal, filtered
// as you type. Mirrors the macOS app's TerminalCommandPalette.
using Ghostty.Interop;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.System;

namespace Ghostty;

internal sealed partial class CommandPalette : Grid
{
    private sealed record Option(string Title, string? Subtitle, string? Shortcut, Action Run);

    /// <summary>Actions that make no sense here (same list as the macOS app, plus GTK's).</summary>
    private static readonly HashSet<string> Unsupported =
    [
        "toggle_tab_overview",
        "toggle_window_decorations",
        "prompt_window_title",
        "show_gtk_inspector",
        "check_for_updates",
    ];

    private const int MaxShown = 200;

    private readonly TextBox _query = new()
    {
        PlaceholderText = "Execute a command…",
        BorderThickness = new Thickness(0),
        Margin = new Thickness(0, 0, 0, 4),
    };
    private readonly ListView _list = new()
    {
        SelectionMode = ListViewSelectionMode.Single,
        IsItemClickEnabled = true,
        MaxHeight = 420,
    };
    private List<Option> _options = [];
    private TerminalView? _target;

    public bool IsOpen => Visibility == Visibility.Visible;

    public CommandPalette()
    {
        Visibility = Visibility.Collapsed;
        // Clicking outside the panel closes it.
        Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        PointerPressed += (_, e) =>
        {
            if (ReferenceEquals(e.OriginalSource, this)) Close();
        };

        var panel = new StackPanel();
        panel.Children.Add(_query);
        panel.Children.Add(_list);
        var card = new Border
        {
            Child = panel,
            Width = 560,
            Margin = new Thickness(0, 40, 0, 0),
            Padding = new Thickness(4),
            CornerRadius = new CornerRadius(8),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Top,
            BorderThickness = new Thickness(1),
            Background = (Brush)Application.Current.Resources["AcrylicInAppFillColorDefaultBrush"],
            BorderBrush = (Brush)Application.Current.Resources["SurfaceStrokeColorFlyoutBrush"],
            Shadow = new ThemeShadow(),
            Translation = new System.Numerics.Vector3(0, 0, 32),
        };
        Children.Add(card);

        _query.TextChanged += (_, _) => Refilter();
        _query.PreviewKeyDown += OnQueryKey;
        _list.ItemClick += (_, e) => Run((e.ClickedItem as FrameworkElement)?.Tag as Option);
    }

    public void Open(TerminalView target)
    {
        _target = target;
        _options = BuildOptions(target);
        _query.Text = "";
        Refilter();
        Visibility = Visibility.Visible;
        _query.Focus(FocusState.Programmatic);
    }

    public void Close()
    {
        if (!IsOpen) return;
        Visibility = Visibility.Collapsed;
        _target?.Focus(FocusState.Programmatic);
    }

    // -----------------------------------------------------------------------
    // Options

    private static List<Option> BuildOptions(TerminalView target)
    {
        var config = GhosttyRuntime.Config;
        var options = new List<Option>();

        foreach (var window in GhosttyRuntime.Windows)
        {
            foreach (var view in window.Views)
            {
                var v = view;
                options.Add(new Option($"Focus: {v.Title}", null, null, () => v.Window?.FocusTerminal(v)));
            }
        }

        if (Native.ConfigGet(config, "command-palette-entry", out CommandList list))
        {
            unsafe
            {
                for (nuint i = 0; i < list.Len; i++)
                {
                    var c = list.Commands[i];
                    if (Unsupported.Contains(Native.Utf8(c.ActionKey) ?? "")) continue;
                    string action = Native.Utf8(c.Action) ?? "";
                    options.Add(new Option(
                        Native.Utf8(c.Title) ?? action,
                        Native.Utf8(c.Description),
                        Native.ShortcutFor(config, action),
                        () => Native.BindingAction(target.Surface, action)));
                }
            }
        }

        // Sorted by title, with ":" sorting before letters so groups stay
        // together, like the macOS palette.
        return options
            .OrderBy(o => o.Title.Replace(':', '\t'), StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    /// <summary>
    /// Score a title against the query: contiguous matches beat scattered
    /// ones, earlier beats later. Null if the query isn't a subsequence.
    /// </summary>
    private static int? Score(string title, string query)
    {
        if (query.Length == 0) return 0;
        int at = title.IndexOf(query, StringComparison.CurrentCultureIgnoreCase);
        if (at >= 0) return at;

        int ti = 0, gaps = 0;
        foreach (char qc in query)
        {
            int found = -1;
            for (int j = ti; j < title.Length; j++)
            {
                if (char.ToLowerInvariant(title[j]) == char.ToLowerInvariant(qc)) { found = j; break; }
            }
            if (found < 0) return null;
            gaps += found - ti;
            ti = found + 1;
        }
        return 1000 + gaps;
    }

    private void Refilter()
    {
        string q = _query.Text.Trim();
        var shown = _options
            .Select(o => (o, score: Score(o.Title, q)))
            .Where(x => x.score != null)
            .OrderBy(x => x.score)
            .Take(MaxShown)
            .Select(x => x.o);

        _list.Items.Clear();
        foreach (var option in shown) _list.Items.Add(Row(option));
        if (_list.Items.Count > 0) _list.SelectedIndex = 0;
    }

    private static FrameworkElement Row(Option o)
    {
        var grid = new Grid { Tag = o, Padding = new Thickness(0, 4, 0, 4) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var text = new StackPanel();
        text.Children.Add(new TextBlock { Text = o.Title, TextTrimming = TextTrimming.CharacterEllipsis });
        if (!string.IsNullOrEmpty(o.Subtitle))
        {
            text.Children.Add(new TextBlock
            {
                Text = o.Subtitle,
                FontSize = 12,
                Opacity = 0.6,
                TextTrimming = TextTrimming.CharacterEllipsis,
            });
        }
        grid.Children.Add(text);

        if (o.Shortcut != null)
        {
            var shortcut = new TextBlock
            {
                Text = o.Shortcut,
                Opacity = 0.6,
                FontSize = 12,
                Margin = new Thickness(12, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center,
            };
            Grid.SetColumn(shortcut, 1);
            grid.Children.Add(shortcut);
        }
        return grid;
    }

    // -----------------------------------------------------------------------
    // Input

    private void OnQueryKey(object sender, KeyRoutedEventArgs e)
    {
        int count = _list.Items.Count;
        switch (e.Key)
        {
            case VirtualKey.Escape:
                Close();
                break;
            case VirtualKey.Down when count > 0:
                _list.SelectedIndex = (_list.SelectedIndex + 1) % count;
                _list.ScrollIntoView(_list.SelectedItem);
                break;
            case VirtualKey.Up when count > 0:
                _list.SelectedIndex = (_list.SelectedIndex - 1 + count) % count;
                _list.ScrollIntoView(_list.SelectedItem);
                break;
            case VirtualKey.Enter:
                Run((_list.SelectedItem as FrameworkElement)?.Tag as Option);
                break;
            default:
                return;
        }
        e.Handled = true;
    }

    private void Run(Option? option)
    {
        Close();
        // Run after the terminal has focus back, so actions that act on the
        // focused terminal see the right one.
        if (option != null) DispatcherQueue.TryEnqueue(() => option.Run());
    }
}
