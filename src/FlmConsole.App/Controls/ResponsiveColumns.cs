using System.Windows;
using System.Windows.Controls;

namespace FlmConsole.App.Controls;

/// <summary>
/// Two-level responsive split: side by side when there is room, stacked when
/// the available width falls below <see cref="Breakpoint"/>.
/// </summary>
/// <remarks>
/// WinUI expresses this with <c>AdaptiveTrigger</c>; WPF has no equivalent for
/// a Grid column set, so this panel centralises the breakpoint and preserves
/// the same behaviour on every page without duplicated visual states.
/// </remarks>
public sealed class ResponsiveColumns : Panel
{
    public static readonly DependencyProperty BreakpointProperty = DependencyProperty.Register(
        nameof(Breakpoint),
        typeof(double),
        typeof(ResponsiveColumns),
        new FrameworkPropertyMetadata(760d, FrameworkPropertyMetadataOptions.AffectsMeasure));

    public static readonly DependencyProperty GapProperty = DependencyProperty.Register(
        nameof(Gap),
        typeof(double),
        typeof(ResponsiveColumns),
        new FrameworkPropertyMetadata(12d, FrameworkPropertyMetadataOptions.AffectsMeasure));

    public static readonly DependencyProperty FirstWeightProperty = DependencyProperty.Register(
        nameof(FirstWeight),
        typeof(double),
        typeof(ResponsiveColumns),
        new FrameworkPropertyMetadata(1d, FrameworkPropertyMetadataOptions.AffectsMeasure));

    public static readonly DependencyProperty SecondWeightProperty = DependencyProperty.Register(
        nameof(SecondWeight),
        typeof(double),
        typeof(ResponsiveColumns),
        new FrameworkPropertyMetadata(1d, FrameworkPropertyMetadataOptions.AffectsMeasure));

    /// <summary>Width below which the two children stack vertically.</summary>
    public double Breakpoint
    {
        get => (double)GetValue(BreakpointProperty);
        set => SetValue(BreakpointProperty, value);
    }

    public double Gap
    {
        get => (double)GetValue(GapProperty);
        set => SetValue(GapProperty, value);
    }

    /// <summary>Relative width of the first child in the wide state.</summary>
    public double FirstWeight
    {
        get => (double)GetValue(FirstWeightProperty);
        set => SetValue(FirstWeightProperty, value);
    }

    /// <summary>Relative width of the second child in the wide state.</summary>
    public double SecondWeight
    {
        get => (double)GetValue(SecondWeightProperty);
        set => SetValue(SecondWeightProperty, value);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        var unconstrained = !double.IsFinite(availableSize.Width);
        var width = unconstrained ? 0 : Math.Max(0, availableSize.Width);
        var stacked = width > 0 && width < Breakpoint;
        var children = VisibleChildren().Take(2).ToArray();

        if (children.Length == 0)
        {
            return new Size(width, 0);
        }

        if (stacked)
        {
            foreach (var child in children)
            {
                child.Measure(new Size(width, double.PositiveInfinity));
            }

            var height = children.Sum(child => child.DesiredSize.Height) +
                         (children.Length > 1 ? Gap : 0);
            return new Size(width, height);
        }

        // A star-sized parent (a page Grid or ScrollViewer) offers infinity
        // during the first measure pass. Treat that as the wide case only when
        // at least one child has a finite minimum; otherwise the split would
        // collapse to two zero-width columns before the first layout pass.
        if (width == 0)
        {
            foreach (var child in children)
            {
                child.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            }

            var desired = children.Sum(child => child.DesiredSize.Width) +
                          (children.Length > 1 ? Gap : 0);
            return new Size(unconstrained ? desired : width,
                children.Max(child => child.DesiredSize.Height));
        }

        if (children.Length == 1)
        {
            children[0].Measure(new Size(width, double.PositiveInfinity));
            return new Size(width, children[0].DesiredSize.Height);
        }

        var (firstWidth, secondWidth) = ResolveWidths(width);
        children[0].Measure(new Size(firstWidth, double.PositiveInfinity));
        children[1].Measure(new Size(secondWidth, double.PositiveInfinity));
        return new Size(width, Math.Max(children[0].DesiredSize.Height, children[1].DesiredSize.Height));
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var width = double.IsFinite(finalSize.Width) ? Math.Max(0, finalSize.Width) : 0;
        var stacked = width > 0 && width < Breakpoint;
        var children = VisibleChildren().Take(2).ToArray();

        if (children.Length == 0)
        {
            return finalSize;
        }

        if (stacked)
        {
            var y = 0d;
            foreach (var child in children)
            {
                // In a stacked layout each card must be allowed to grow with
                // its content; the Scroller outside this panel owns scrolling.
                var childHeight = child.DesiredSize.Height;
                child.Arrange(new Rect(0, y, width, childHeight));
                y += childHeight + Gap;
            }

            return finalSize;
        }

        // No finite width (Infinity during an unconstrained pass, or zero):
        // arrange the children at their desired sizes instead of collapsing
        // them to zero width. This also keeps Measure/Arrange consistent for
        // an unconstrained horizontal parent.
        if (width <= 0)
        {
            var x = 0d;
            var rowHeight = children.Max(child => child.DesiredSize.Height);
            foreach (var child in children)
            {
                var childWidth = child.DesiredSize.Width;
                child.Arrange(new Rect(x, 0, childWidth, rowHeight));
                x += childWidth + Gap;
            }

            return finalSize;
        }

        // A lone visible child owns the whole row, matching Measure (which
        // measured it at full width). Giving it the weighted column width made
        // it snap to half width whenever the sibling was collapsed.
        if (children.Length == 1)
        {
            children[0].Arrange(new Rect(0, 0, width, children[0].DesiredSize.Height));
            return finalSize;
        }

        var (firstWidth, secondWidth) = ResolveWidths(width);
        var height = children.Max(child => child.DesiredSize.Height);
        children[0].Arrange(new Rect(0, 0, firstWidth, height));
        children[1].Arrange(new Rect(firstWidth + Gap, 0, secondWidth, height));

        return finalSize;
    }

    private (double First, double Second) ResolveWidths(double availableWidth)
    {
        var total = Math.Max(0.01, FirstWeight + SecondWeight);
        var usable = Math.Max(0, availableWidth - Gap);
        return (usable * FirstWeight / total, usable * SecondWeight / total);
    }

    private UIElement[] VisibleChildren() =>
        InternalChildren
            .Cast<UIElement>()
            .Where(child => child.Visibility != Visibility.Collapsed)
            .ToArray();
}
