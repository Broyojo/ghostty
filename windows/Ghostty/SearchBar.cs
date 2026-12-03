// The find bar shown over a terminal (start_search, Ctrl+Shift+F), like the
// macOS app's SurfaceSearchOverlay: type to search, Enter / Shift+Enter or
// the arrows to move between matches, Esc to close.
using Ghostty.Interop;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.System;

namespace Ghostty;

internal sealed partial class SearchBar : Grid
{
    /// <summary>Shared across terminals, like a find pasteboard: a new search starts from it.</summary>
    private static string _lastNeedle = "";

    private readonly TerminalView _view;
    private readonly TextBox _box = new()
    {
        PlaceholderText = "Search",
        Width = 220,
        VerticalAlignment = VerticalAlignment.Center,
    };
    private readonly TextBlock _count = new()
    {
        Opacity = 0.7,
        FontSize = 12,
        MinWidth = 48,
        TextAlignment = TextAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center,
        Margin = new Thickness(8, 0, 4, 0),
    };
    private readonly DispatcherTimer _debounce = new() { Interval = TimeSpan.FromMilliseconds(300) };
    private long? _total, _selected;

    public bool IsOpen => Visibility == Visibility.Visible;

    public SearchBar(TerminalView view)
    {
        _view = view;
        Visibility = Visibility.Collapsed;
        HorizontalAlignment = HorizontalAlignment.Right;
        VerticalAlignment = VerticalAlignment.Top;
        Margin = new Thickness(0, 8, 12, 0);

        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(_box);
        row.Children.Add(_count);
        row.Children.Add(IconButton("", "Previous match (Shift+Enter)", () => Navigate(next: false)));
        row.Children.Add(IconButton("", "Next match (Enter)", () => Navigate(next: true)));
        row.Children.Add(IconButton("", "Close (Esc)", () => Close(endSearch: true)));
        Children.Add(new Border
        {
            Child = row,
            Padding = new Thickness(6),
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(1),
            Background = (Brush)Application.Current.Resources["AcrylicInAppFillColorDefaultBrush"],
            BorderBrush = (Brush)Application.Current.Resources["SurfaceStrokeColorFlyoutBrush"],
            Shadow = new ThemeShadow(),
            Translation = new System.Numerics.Vector3(0, 0, 16),
        });

        _box.TextChanged += (_, _) => OnNeedleChanged();
        _box.PreviewKeyDown += OnKey;
        _debounce.Tick += (_, _) =>
        {
            _debounce.Stop();
            SendNeedle();
        };
        UpdateCount();
    }

    private static Button IconButton(string glyph, string tip, Action onClick)
    {
        var b = new Button
        {
            Content = new FontIcon { Glyph = glyph, FontSize = 12 },
            Padding = new Thickness(8, 6, 8, 6),
            Margin = new Thickness(2, 0, 0, 0),
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            BorderThickness = new Thickness(0),
        };
        ToolTipService.SetToolTip(b, tip);
        b.Click += (_, _) => onClick();
        return b;
    }

    /// <summary>start_search: show the bar, with the given needle if any.</summary>
    public void Open(string needle)
    {
        if (needle.Length > 0) _lastNeedle = needle;
        bool wasOpen = IsOpen;
        Visibility = Visibility.Visible;
        if (!wasOpen || needle.Length > 0)
        {
            _box.Text = needle.Length > 0 ? needle : _lastNeedle;
            SendNeedle();
        }
        _box.Focus(FocusState.Programmatic);
        _box.SelectAll();
    }

    /// <summary>Hide the bar. With endSearch, also tell the terminal (closing from the UI).</summary>
    public void Close(bool endSearch)
    {
        if (!IsOpen) return;
        _debounce.Stop();
        Visibility = Visibility.Collapsed;
        _total = _selected = null;
        UpdateCount();
        if (endSearch) Native.BindingAction(_view.Surface, "end_search");
        _view.Focus(FocusState.Programmatic);
    }

    public void SetTotal(long total)
    {
        _total = total >= 0 ? total : null;
        UpdateCount();
    }

    public void SetSelected(long selected)
    {
        _selected = selected >= 0 ? selected : null;
        UpdateCount();
    }

    private void UpdateCount()
    {
        _count.Text = _total is { } t
            ? _selected is { } s ? $"{s + 1}/{t}" : $"-/{t}"
            : "";
    }

    private void OnNeedleChanged()
    {
        _lastNeedle = _box.Text;
        // Like macOS: short needles are expensive to search for and usually
        // still being typed, so wait a moment before sending them.
        _debounce.Stop();
        if (_box.Text.Length is 0 or >= 3) SendNeedle();
        else _debounce.Start();
    }

    private void SendNeedle() => Native.BindingAction(_view.Surface, $"search:{_box.Text}");

    private void Navigate(bool next)
    {
        // Flush a pending short needle first so we navigate the right search.
        if (_debounce.IsEnabled)
        {
            _debounce.Stop();
            SendNeedle();
        }
        Native.BindingAction(_view.Surface, next ? "navigate_search:next" : "navigate_search:previous");
    }

    private void OnKey(object sender, KeyRoutedEventArgs e)
    {
        switch (e.Key)
        {
            case VirtualKey.Enter:
                bool shift = Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Shift)
                    .HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);
                Navigate(next: !shift);
                break;
            case VirtualKey.Escape:
                Close(endSearch: true);
                break;
            default:
                return;
        }
        e.Handled = true;
    }
}
