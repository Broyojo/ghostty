// A terminal's scrollbar, like the macOS app's SurfaceScrollView: an overlay
// on the right edge showing where the viewport is in the scrollback.
// libghostty reports the position (the scrollbar action); dragging the bar
// scrolls with scroll_to_row.
//
// `scrollbar = system` follows Windows' "Always show scrollbars" setting.
// With it off (the default), the bar shows while you're scrolled back into
// the history or the mouse is near the edge, and fades out otherwise.
using Ghostty.Interop;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;

namespace Ghostty;

internal sealed class TerminalScroller
{
    private static readonly Windows.UI.ViewManagement.UISettings SystemSettings = new();

    private readonly TerminalView _view;
    private readonly DispatcherTimer _hide = new() { Interval = TimeSpan.FromSeconds(1.5) };
    private ulong _total, _offset, _len;
    private ulong? _lastSentRow;
    private bool _hovering;

    public ScrollBar Bar { get; } = new()
    {
        Orientation = Orientation.Vertical,
        HorizontalAlignment = HorizontalAlignment.Right,
        VerticalAlignment = VerticalAlignment.Stretch,
        IndicatorMode = ScrollingIndicatorMode.MouseIndicator,
        IsTabStop = false,
        AllowFocusOnInteraction = false,
        SmallChange = 1,
        Visibility = Visibility.Collapsed,
    };

    public TerminalScroller(TerminalView view)
    {
        _view = view;
        Bar.Scroll += OnScroll;
        Bar.PointerEntered += (_, _) => { _hovering = true; Update(); };
        Bar.PointerExited += (_, _) => { _hovering = false; Update(); };
        _hide.Tick += (_, _) =>
        {
            _hide.Stop();
            if (!_hovering && AtBottom) Bar.Visibility = Visibility.Collapsed;
        };
    }

    private bool AtBottom => _offset + _len >= _total;

    private static bool Enabled =>
        !(Native.ConfigGetString(GhosttyRuntime.Config, "scrollbar") is "never");

    /// <summary>The scrollbar action: total rows, the viewport's first row, and its height.</summary>
    public void Set(ulong total, ulong offset, ulong len)
    {
        bool moved = offset != _offset;
        _total = total;
        _offset = offset;
        _len = len;
        if (moved) _lastSentRow = null;

        Bar.Maximum = total > len ? total - len : 0;
        Bar.ViewportSize = Math.Max(1, len);
        Bar.LargeChange = Math.Max(1, len);
        Bar.Value = offset;
        Update();
    }

    /// <summary>The mouse moved over the terminal: show the bar when it's near the right edge.</summary>
    public void PointerAt(double x)
    {
        bool near = x >= _view.ActualWidth - 24;
        if (near == _hovering) return;
        _hovering = near;
        Update();
    }

    private void Update()
    {
        bool scrollable = _total > _len;
        if (!Enabled || !scrollable)
        {
            Bar.Visibility = Visibility.Collapsed;
            return;
        }

        if (!SystemSettings.AutoHideScrollBars || _hovering || !AtBottom)
        {
            _hide.Stop();
            Bar.Visibility = Visibility.Visible;
        }
        else if (Bar.Visibility == Visibility.Visible && !_hide.IsEnabled)
        {
            // Back at the bottom: fade out after a moment.
            _hide.Start();
        }
    }

    private void OnScroll(object sender, ScrollEventArgs e)
    {
        if (_view.Surface == 0) return;
        ulong row = (ulong)Math.Max(0, Math.Round(e.NewValue));
        if (row == _lastSentRow) return;
        _lastSentRow = row;
        Native.BindingAction(_view.Surface, $"scroll_to_row:{row}");
    }
}
