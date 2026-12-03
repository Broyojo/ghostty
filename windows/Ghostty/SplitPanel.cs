// A tab's terminals: a binary tree of splits, laid out by SplitPanel. Same
// model as the macOS app's SplitTree (macos/Sources/Features/Splits): leaves
// are terminals, branches split their bounds between two children by a ratio.
using Ghostty.Interop;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;

namespace Ghostty;

internal abstract class SplitNode
{
    public SplitBranch? Parent;

    /// <summary>Bounds from the last layout, in the panel's coordinates (DIPs).</summary>
    public Rect Bounds;

    public abstract IEnumerable<TerminalView> Leaves();

    /// <summary>
    /// How many leaves this node lines up along a split direction: siblings
    /// in the same direction add up, perpendicular ones overlap. Used to
    /// equalize splits so every terminal in a row gets the same size.
    /// </summary>
    public abstract int Weight(bool horizontal);
}

internal sealed class SplitLeaf(TerminalView view) : SplitNode
{
    public TerminalView View { get; } = view;
    public override IEnumerable<TerminalView> Leaves() { yield return View; }
    public override int Weight(bool horizontal) => 1;
}

internal sealed class SplitBranch : SplitNode
{
    /// <summary>True: children side by side (left | right). False: stacked (top / bottom).</summary>
    public required bool Horizontal;
    public required SplitNode First;
    public required SplitNode Second;
    public double Ratio = 0.5;
    public SplitDivider? Divider;

    public override IEnumerable<TerminalView> Leaves() => First.Leaves().Concat(Second.Leaves());

    public override int Weight(bool horizontal) => Horizontal == horizontal
        ? First.Weight(horizontal) + Second.Weight(horizontal)
        : Math.Max(First.Weight(horizontal), Second.Weight(horizontal));
}

internal sealed class SplitPanel : Panel
{
    /// <summary>Visible width of a divider line.</summary>
    private const double DividerLine = 1;

    /// <summary>Width of the area around a divider that can be dragged.</summary>
    private const double DividerHit = 8;

    private const double MinRatio = 0.1, MaxRatio = 0.9;

    private SplitNode? _root;
    private SplitLeaf? _zoomed;
    private bool _active = true;

    public MainWindow Window { get; private set; }

    /// <summary>Move this tab to another window (undo, tab tear-out).</summary>
    internal void MoveToWindow(MainWindow window)
    {
        Window = window;
        foreach (var v in Views) v.Window = window;
    }

    /// <summary>The terminal that last had focus in this tab.</summary>
    public TerminalView? Focused { get; private set; }

    public string Title => Focused?.DisplayTitle ?? "Ghostty";

    /// <summary>Raised when the focused terminal or its title changes.</summary>
    public event EventHandler? TitleChanged;

    public SplitPanel(MainWindow window, TerminalView first)
    {
        Window = window;
        // Hit-testing needs a background; terminals paint over it.
        Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        _root = new SplitLeaf(first);
        Adopt(first);
    }

    public bool IsEmpty => _root == null;

    /// <summary>The split tree, for saving the session.</summary>
    internal SplitNode? Root => _root;
    public bool IsZoomed => _zoomed != null;
    public IEnumerable<TerminalView> Views => _root?.Leaves() ?? Array.Empty<TerminalView>();

    // -----------------------------------------------------------------------
    // Tree edits

    /// <summary>Split <paramref name="at"/>, putting <paramref name="view"/> on the given side.</summary>
    public SplitBranch? Split(TerminalView at, TerminalView view, SplitDirection direction)
    {
        var leaf = FindLeaf(at);
        if (leaf == null) return null;

        var newLeaf = new SplitLeaf(view);
        bool newFirst = direction is SplitDirection.Left or SplitDirection.Up;
        var branch = new SplitBranch
        {
            Horizontal = direction is SplitDirection.Left or SplitDirection.Right,
            First = newFirst ? newLeaf : leaf,
            Second = newFirst ? leaf : newLeaf,
        };
        Replace(leaf, branch);
        leaf.Parent = branch;
        newLeaf.Parent = branch;
        branch.Divider = new SplitDivider(this, branch);
        Children.Add(branch.Divider);

        Adopt(view);
        SetZoom(null);
        InvalidateArrange();
        return branch;
    }

    /// <summary>Where a removed terminal was, to put it back (undo): beside Sibling.</summary>
    internal sealed record RemovedSplit(SplitNode Sibling, bool ViewFirst, bool Horizontal, double Ratio);

    /// <summary>
    /// Take a terminal out of the tree; its sibling takes its place.
    /// Returns where it was, or null if it was the only one.
    /// </summary>
    public RemovedSplit? Remove(TerminalView view)
    {
        var leaf = FindLeaf(view);
        if (leaf == null) return null;

        Children.Remove(view);
        view.GotFocus -= OnViewGotFocus;
        view.TitleChanged -= OnViewTitleChanged;
        if (_zoomed == leaf) SetZoom(null);

        var parent = leaf.Parent;
        if (parent == null)
        {
            _root = null;
            Focused = null;
            return null;
        }

        var sibling = parent.First == leaf ? parent.Second : parent.First;
        var removed = new RemovedSplit(sibling, parent.First == leaf, parent.Horizontal, parent.Ratio);
        Replace(parent, sibling);
        if (parent.Divider != null) Children.Remove(parent.Divider);

        if (ReferenceEquals(Focused, view))
        {
            // Focus the terminal that took the closed one's place.
            var next = sibling.Leaves().First();
            Focused = next;
            if (_active) next.Focus(FocusState.Programmatic);
            TitleChanged?.Invoke(this, EventArgs.Empty);
        }
        UpdateDimming();
        InvalidateArrange();
        return removed;
    }

    /// <summary>
    /// Put a removed terminal back where it was. False if the place is
    /// gone (its sibling was closed since).
    /// </summary>
    public bool Restore(TerminalView view, RemovedSplit removed)
    {
        if (!Contains(removed.Sibling)) return false;
        var leaf = new SplitLeaf(view);
        var branch = new SplitBranch
        {
            Horizontal = removed.Horizontal,
            First = removed.ViewFirst ? leaf : removed.Sibling,
            Second = removed.ViewFirst ? removed.Sibling : leaf,
            Ratio = removed.Ratio,
        };
        Replace(removed.Sibling, branch);
        leaf.Parent = branch;
        removed.Sibling.Parent = branch;
        branch.Divider = new SplitDivider(this, branch);
        Children.Add(branch.Divider);

        Adopt(view);
        SetZoom(null);
        SetFocused(view);
        if (_active) view.Focus(FocusState.Programmatic);
        InvalidateArrange();
        return true;
    }

    private bool Contains(SplitNode node)
    {
        var n = node;
        while (n.Parent != null) n = n.Parent;
        return ReferenceEquals(n, _root);
    }

    private void Replace(SplitNode old, SplitNode replacement)
    {
        var parent = old.Parent;
        replacement.Parent = parent;
        if (parent == null) _root = replacement;
        else if (parent.First == old) parent.First = replacement;
        else parent.Second = replacement;
    }

    private void Adopt(TerminalView view)
    {
        view.Panel = this;
        // Terminals go under the dividers so the dividers stay draggable.
        Children.Insert(0, view);
        view.GotFocus += OnViewGotFocus;
        view.TitleChanged += OnViewTitleChanged;
        Focused ??= view;
        ApplyVisibility();
    }

    private SplitLeaf? FindLeaf(TerminalView view) => FindLeaf(_root, view);

    private static SplitLeaf? FindLeaf(SplitNode? node, TerminalView view) => node switch
    {
        SplitLeaf l when ReferenceEquals(l.View, view) => l,
        SplitBranch b => FindLeaf(b.First, view) ?? FindLeaf(b.Second, view),
        _ => null,
    };

    // -----------------------------------------------------------------------
    // Focus, visibility, zoom

    /// <summary>Make a terminal the one to focus when this tab is shown.</summary>
    public void SetFocused(TerminalView view)
    {
        if (FindLeaf(view) == null || ReferenceEquals(Focused, view)) return;
        Focused = view;
        UpdateDimming();
        TitleChanged?.Invoke(this, EventArgs.Empty);
    }

    private void OnViewGotFocus(object sender, RoutedEventArgs e)
    {
        if (sender is not TerminalView view || ReferenceEquals(Focused, view)) return;
        Focused = view;
        UpdateDimming();
        TitleChanged?.Invoke(this, EventArgs.Empty);
    }

    private void OnViewTitleChanged(object? sender, EventArgs e)
    {
        if (ReferenceEquals(sender, Focused)) TitleChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Show or hide the whole tab. Hidden terminals stop rendering.</summary>
    public void SetActive(bool active)
    {
        _active = active;
        Visibility = active ? Visibility.Visible : Visibility.Collapsed;
        ApplyVisibility();
    }

    public void FocusTerminal() => Focused?.Focus(FocusState.Programmatic);

    public void ToggleZoom(TerminalView view)
    {
        var leaf = FindLeaf(view);
        if (leaf == null || _root is SplitLeaf) return;
        SetZoom(_zoomed == leaf ? null : leaf);
        view.Focus(FocusState.Programmatic);
    }

    private void SetZoom(SplitLeaf? leaf)
    {
        _zoomed = leaf;
        ApplyVisibility();
        InvalidateArrange();
    }

    private void ApplyVisibility()
    {
        foreach (var child in Children)
        {
            if (child is SplitDivider d) d.Visibility = _zoomed == null ? Visibility.Visible : Visibility.Collapsed;
        }
        foreach (var v in Views)
            v.SetVisible(_active && (_zoomed == null || ReferenceEquals(_zoomed.View, v)));
        UpdateDimming();
    }

    /// <summary>Re-read colors from the app style (after a config change).</summary>
    public void ApplyStyle()
    {
        foreach (var child in Children)
            if (child is SplitDivider d) d.ApplyStyle();
        UpdateDimming();
    }

    private void UpdateDimming()
    {
        bool several = _root is SplitBranch && _zoomed == null;
        foreach (var v in Views) v.SetDimmed(several && !ReferenceEquals(v, Focused));
    }

    // -----------------------------------------------------------------------
    // Navigation and resizing

    /// <summary>Focus another split. Returns false if there's nothing in that direction.</summary>
    public bool GotoSplit(TerminalView from, GotoSplit target)
    {
        var current = FindLeaf(from);
        if (current == null || _root is not SplitBranch) return false;

        var leaves = Leaves(_root).ToList();
        SplitLeaf? next;
        int i = leaves.IndexOf(current);
        switch (target)
        {
            case Interop.GotoSplit.Previous:
                next = leaves[(i - 1 + leaves.Count) % leaves.Count];
                break;
            case Interop.GotoSplit.Next:
                next = leaves[(i + 1) % leaves.Count];
                break;
            default:
                next = Nearest(current, leaves, target);
                break;
        }
        if (next == null) return false;

        if (_zoomed != null) SetZoom(null);
        next.View.Focus(FocusState.Programmatic);
        return true;
    }

    private static IEnumerable<SplitLeaf> Leaves(SplitNode node) => node switch
    {
        SplitLeaf l => new[] { l },
        SplitBranch b => Leaves(b.First).Concat(Leaves(b.Second)),
        _ => Array.Empty<SplitLeaf>(),
    };

    /// <summary>The closest leaf in a direction: least gap, then best lined up.</summary>
    private static SplitLeaf? Nearest(SplitLeaf from, List<SplitLeaf> leaves, GotoSplit direction)
    {
        const double eps = 2;
        var a = from.Bounds;
        SplitLeaf? best = null;
        double bestGap = double.MaxValue, bestOffset = double.MaxValue;
        foreach (var leaf in leaves)
        {
            if (leaf == from) continue;
            var b = leaf.Bounds;
            double gap, offset;
            switch (direction)
            {
                case Interop.GotoSplit.Left when b.Right <= a.Left + eps:
                    gap = a.Left - b.Right; offset = Math.Abs(Center(a).Y - Center(b).Y); break;
                case Interop.GotoSplit.Right when b.Left >= a.Right - eps:
                    gap = b.Left - a.Right; offset = Math.Abs(Center(a).Y - Center(b).Y); break;
                case Interop.GotoSplit.Up when b.Bottom <= a.Top + eps:
                    gap = a.Top - b.Bottom; offset = Math.Abs(Center(a).X - Center(b).X); break;
                case Interop.GotoSplit.Down when b.Top >= a.Bottom - eps:
                    gap = b.Top - a.Bottom; offset = Math.Abs(Center(a).X - Center(b).X); break;
                default:
                    continue;
            }
            if (gap < bestGap - eps || (Math.Abs(gap - bestGap) <= eps && offset < bestOffset))
            {
                best = leaf;
                bestGap = gap;
                bestOffset = offset;
            }
        }
        return best;
    }

    private static Point Center(Rect r) => new(r.X + r.Width / 2, r.Y + r.Height / 2);

    /// <summary>Move the nearest divider on that side of the terminal by some pixels.</summary>
    public void ResizeSplit(TerminalView view, ResizeSplitDirection direction, int amount)
    {
        var leaf = FindLeaf(view);
        if (leaf == null) return;
        bool horizontal = direction is ResizeSplitDirection.Left or ResizeSplitDirection.Right;

        SplitBranch? branch = leaf.Parent;
        while (branch != null && branch.Horizontal != horizontal) branch = branch.Parent;
        if (branch == null) return;

        double extent = horizontal ? branch.Bounds.Width : branch.Bounds.Height;
        if (extent <= 0) return;
        double scale = XamlRoot?.RasterizationScale ?? 1.0;
        double delta = amount / scale / extent;
        if (direction is ResizeSplitDirection.Left or ResizeSplitDirection.Up) delta = -delta;
        branch.Ratio = Math.Clamp(branch.Ratio + delta, MinRatio, MaxRatio);
        InvalidateArrange();
    }

    public void Equalize()
    {
        Equalize(_root);
        InvalidateArrange();
    }

    private static void Equalize(SplitNode? node)
    {
        if (node is not SplitBranch b) return;
        double first = b.First.Weight(b.Horizontal), second = b.Second.Weight(b.Horizontal);
        b.Ratio = first / (first + second);
        Equalize(b.First);
        Equalize(b.Second);
    }

    /// <summary>Called by a divider being dragged to <paramref name="position"/> (panel coordinates).</summary>
    internal void DragDivider(SplitBranch branch, Point position)
    {
        var r = branch.Bounds;
        double ratio = branch.Horizontal
            ? (position.X - r.X) / Math.Max(1, r.Width)
            : (position.Y - r.Y) / Math.Max(1, r.Height);
        branch.Ratio = Math.Clamp(ratio, MinRatio, MaxRatio);
        InvalidateArrange();
    }

    // -----------------------------------------------------------------------
    // Layout

    protected override Size MeasureOverride(Size available)
    {
        var size = new Size(
            double.IsInfinity(available.Width) ? 0 : available.Width,
            double.IsInfinity(available.Height) ? 0 : available.Height);
        foreach (var child in Children) child.Measure(size);
        return size;
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var all = new Rect(0, 0, finalSize.Width, finalSize.Height);
        if (_root != null) Layout(_root, all);
        if (_zoomed != null)
        {
            _zoomed.Bounds = all;
            _zoomed.View.Arrange(all);
        }
        return finalSize;
    }

    private void Layout(SplitNode node, Rect r)
    {
        node.Bounds = r;
        switch (node)
        {
            case SplitLeaf leaf:
                leaf.View.Arrange(r);
                break;

            case SplitBranch b:
            {
                double extent = b.Horizontal ? r.Width : r.Height;
                double first = Math.Max(0, Math.Round((extent - DividerLine) * b.Ratio));
                double second = Math.Max(0, extent - DividerLine - first);
                if (b.Horizontal)
                {
                    Layout(b.First, new Rect(r.X, r.Y, first, r.Height));
                    Layout(b.Second, new Rect(r.X + first + DividerLine, r.Y, second, r.Height));
                    b.Divider?.Arrange(new Rect(
                        r.X + first + DividerLine / 2 - DividerHit / 2, r.Y, DividerHit, r.Height));
                }
                else
                {
                    Layout(b.First, new Rect(r.X, r.Y, r.Width, first));
                    Layout(b.Second, new Rect(r.X, r.Y + first + DividerLine, r.Width, second));
                    b.Divider?.Arrange(new Rect(
                        r.X, r.Y + first + DividerLine / 2 - DividerHit / 2, r.Width, DividerHit));
                }
                break;
            }
        }
    }
}

/// <summary>The line between two splits; drag it to resize them.</summary>
internal sealed partial class SplitDivider : Grid
{
    private readonly SplitPanel _panel;
    private readonly SplitBranch _branch;
    private bool _dragging;
    private readonly Rectangle _line;

    public void ApplyStyle() => _line.Fill = new SolidColorBrush(GhosttyRuntime.Style.DividerColor);

    public SplitDivider(SplitPanel panel, SplitBranch branch)
    {
        _panel = panel;
        _branch = branch;
        // Transparent, not null: the whole hit area takes pointer input.
        Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        Children.Add(_line = new Rectangle
        {
            Fill = new SolidColorBrush(GhosttyRuntime.Style.DividerColor),
            Width = branch.Horizontal ? 1 : double.NaN,
            Height = branch.Horizontal ? double.NaN : 1,
            HorizontalAlignment = branch.Horizontal ? HorizontalAlignment.Center : HorizontalAlignment.Stretch,
            VerticalAlignment = branch.Horizontal ? VerticalAlignment.Stretch : VerticalAlignment.Center,
            IsHitTestVisible = false,
        });
        ProtectedCursor = InputSystemCursor.Create(branch.Horizontal
            ? InputSystemCursorShape.SizeWestEast
            : InputSystemCursorShape.SizeNorthSouth);

        PointerPressed += OnPressed;
        PointerMoved += OnMoved;
        PointerReleased += (_, e) => { _dragging = false; ReleasePointerCapture(e.Pointer); e.Handled = true; };
        PointerCaptureLost += (_, _) => _dragging = false;
        DoubleTapped += (_, e) => { _panel.Equalize(); e.Handled = true; };
    }

    private void OnPressed(object sender, PointerRoutedEventArgs e)
    {
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        _dragging = CapturePointer(e.Pointer);
        e.Handled = true;
    }

    private void OnMoved(object sender, PointerRoutedEventArgs e)
    {
        if (!_dragging) return;
        _panel.DragDivider(_branch, e.GetCurrentPoint(_panel).Position);
        e.Handled = true;
    }
}
