using System.Windows;
using System.Windows.Controls;

namespace FlmConsole.App.Controls;

/// <summary>
/// Equal-width, equal-height cells that reflow to fewer columns as the window
/// narrows, like WinUI's <c>ItemsRepeater</c> with a uniform grid layout.
/// </summary>
public sealed class ResponsiveGrid : Panel
{
    public static readonly DependencyProperty MinItemWidthProperty = DependencyProperty.Register(
        nameof(MinItemWidth),
        typeof(double),
        typeof(ResponsiveGrid),
        new FrameworkPropertyMetadata(240d, FrameworkPropertyMetadataOptions.AffectsMeasure));

    public static readonly DependencyProperty GapProperty = DependencyProperty.Register(
        nameof(Gap),
        typeof(double),
        typeof(ResponsiveGrid),
        new FrameworkPropertyMetadata(10d, FrameworkPropertyMetadataOptions.AffectsMeasure));

    public static readonly DependencyProperty FirstItemWeightProperty = DependencyProperty.Register(
        nameof(FirstItemWeight),
        typeof(double),
        typeof(ResponsiveGrid),
        new FrameworkPropertyMetadata(
            1d,
            FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsArrange));

    public double MinItemWidth
    {
        get => (double)GetValue(MinItemWidthProperty);
        set => SetValue(MinItemWidthProperty, value);
    }

    public double Gap
    {
        get => (double)GetValue(GapProperty);
        set => SetValue(GapProperty, value);
    }

    /// <summary>
    /// Width weight of the first child relative to each subsequent child. A
    /// text field followed by two buttons uses 5:1:1 so the path keeps its
    /// space instead of being split into three equal, mostly empty cells.
    /// </summary>
    public double FirstItemWeight
    {
        get => (double)GetValue(FirstItemWeightProperty);
        set => SetValue(FirstItemWeightProperty, value);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        var width = double.IsFinite(availableSize.Width) ? Math.Max(0, availableSize.Width) : double.PositiveInfinity;
        var children = VisibleChildren();
        if (children.Length == 0)
        {
            return new Size(double.IsFinite(width) ? width : 0, 0);
        }

        var layout = ResolveLayout(width, children.Length);
        for (var i = 0; i < children.Length; i++)
        {
            var childWidth = i == 0 ? layout.FirstWidth : layout.ItemWidth;
            children[i].Measure(new Size(childWidth, double.PositiveInfinity));
        }

        var rows = (int)Math.Ceiling(children.Length / (double)layout.Columns);
        var maxRow = children.Max(child => child.DesiredSize.Height);
        var totalHeight = rows == 0 ? 0 : rows * maxRow + Gap * (rows - 1);

        // An unconstrained width has no finite value to report: advertise one
        // cell so a horizontal scroller/StackPanel does not collapse the panel.
        var desiredWidth = double.IsFinite(width) ? width : layout.ItemWidth;
        return new Size(desiredWidth, totalHeight);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var width = double.IsFinite(finalSize.Width) ? Math.Max(0, finalSize.Width) : double.PositiveInfinity;
        var children = VisibleChildren();
        if (children.Length == 0)
        {
            return finalSize;
        }

        var layout = ResolveLayout(width, children.Length);
        var itemHeight = children.Max(child => child.DesiredSize.Height);

        for (var i = 0; i < children.Length; i++)
        {
            var row = i / layout.Columns;
            var column = i % layout.Columns;
            var isFirst = i == 0;
            var widthForCell = isFirst ? layout.FirstWidth : layout.ItemWidth;
            var x = column == 0
                ? 0
                : layout.FirstWidth + Gap + (column - 1) * (layout.ItemWidth + Gap);

            // A partial last row keeps the same cell width as every other row.
            // Making those cells fill the width turned the fourth status card
            // of a three-column row into one huge card at narrow sizes.
            children[i].Arrange(new Rect(
                x,
                row * (itemHeight + Gap),
                widthForCell,
                itemHeight));
        }

        return finalSize;
    }

    /// <summary>
    /// Computes columns and cell widths. Every row sums to the usable width:
    /// the first cell takes <c>FirstItemWeight</c> shares and every other cell
    /// takes one share, so the row never overflows and a wrapped row starts at
    /// x = 0. Measure and Arrange both go through this method so they can never
    /// disagree.
    /// </summary>
    private (int Columns, double FirstWidth, double ItemWidth) ResolveLayout(double width, int childCount)
    {
        var gap = Math.Max(0, Gap);
        var min = Math.Max(1, MinItemWidth);
        var firstWeight = Math.Max(0.01, FirstItemWeight);

        // Unconstrained (Infinity) or no room at all: fall back to a single
        // column at the minimum cell width instead of collapsing to zero.
        if (!double.IsFinite(width) || width <= 0)
        {
            return (1, min, min);
        }

        var columns = Math.Max(1, Math.Min(childCount,
            (int)Math.Floor((width + gap) / (min + gap))));
        var usable = Math.Max(0, width - gap * (columns - 1));

        // A single column means one cell per row: the first child's weight has
        // no siblings to share the row with, so every cell is the full width.
        if (columns == 1)
        {
            return (1, usable, usable);
        }

        var totalWeight = firstWeight + columns - 1;
        var first = usable * firstWeight / totalWeight;
        var others = usable / totalWeight;
        return (columns, first, others);
    }

    /// <summary>
    /// Collapsed children must not reserve a grid cell. Conditional toolbar
    /// items (the server badge, an unavailable model banner) would otherwise
    /// create empty columns and force the remaining controls onto a new row.
    /// </summary>
    private UIElement[] VisibleChildren() =>
        InternalChildren
            .Cast<UIElement>()
            .Where(child => child.Visibility != Visibility.Collapsed)
            .ToArray();
}
