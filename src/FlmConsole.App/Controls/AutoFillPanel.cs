using System.Windows;
using System.Windows.Controls;

namespace FlmConsole.App.Controls;

/// <summary>
/// Lays children out in rows that fill the available width, like CSS
/// <c>grid-template-columns: repeat(auto-fill, minmax(MinItemWidth, 1fr))</c>.
/// </summary>
/// <remarks>
/// A <see cref="WrapPanel"/> with a fixed <c>ItemWidth</c> either clips or leaves
/// a ragged gap at the column-count boundary; this panel distributes the leftover
/// space evenly instead, so cards grow and shrink with the window and the
/// transition between column counts stays tidy.
/// </remarks>
public sealed class AutoFillPanel : Panel
{
    private double _measuredWidth = double.NaN;
    private int _measuredColumns;
    private List<double> _measuredRowHeights = [];

    public static readonly DependencyProperty MinItemWidthProperty = DependencyProperty.Register(
        nameof(MinItemWidth),
        typeof(double),
        typeof(AutoFillPanel),
        new FrameworkPropertyMetadata(288d, FrameworkPropertyMetadataOptions.AffectsMeasure));

    public static readonly DependencyProperty GapProperty = DependencyProperty.Register(
        nameof(Gap),
        typeof(double),
        typeof(AutoFillPanel),
        new FrameworkPropertyMetadata(10d, FrameworkPropertyMetadataOptions.AffectsMeasure));

    /// <summary>Smallest width a card may take before a new column starts.</summary>
    public double MinItemWidth
    {
        get => (double)GetValue(MinItemWidthProperty);
        set => SetValue(MinItemWidthProperty, value);
    }

    /// <summary>Space between cards, horizontally and vertically.</summary>
    public double Gap
    {
        get => (double)GetValue(GapProperty);
        set => SetValue(GapProperty, value);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        var (columns, itemWidth) = ResolveColumns(availableSize.Width);

        // Cards have their own intrinsic height, so measure with an unbounded
        // height rather than a fixed row height.
        var rowHeights = new List<double>();
        var rowHeight = 0d;
        var inRow = 0;

        foreach (UIElement child in InternalChildren)
        {
            if (child is null)
            {
                continue;
            }

            child.Measure(new Size(itemWidth, double.PositiveInfinity));
            rowHeight = Math.Max(rowHeight, child.DesiredSize.Height);
            inRow++;

            if (inRow == columns)
            {
                rowHeights.Add(rowHeight);
                rowHeight = 0d;
                inRow = 0;
            }
        }

        if (inRow > 0)
        {
            rowHeights.Add(rowHeight);
        }

        _measuredWidth = availableSize.Width;
        _measuredColumns = columns;
        _measuredRowHeights = rowHeights;

        var totalHeight = rowHeights.Sum() + Gap * Math.Max(0, rowHeights.Count - 1);

        var width = double.IsInfinity(availableSize.Width)
            ? Math.Max(itemWidth, MinItemWidth)
            : availableSize.Width;

        return new Size(width, totalHeight);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var (columns, itemWidth) = ResolveColumns(finalSize.Width);

        // Reuse the heights measured in the measure pass when the width did not
        // change. Re-measuring 78 card templates inside arrange cost seconds.
        List<double> rowHeights;
        if (Math.Abs(finalSize.Width - _measuredWidth) < 0.5
            && columns == _measuredColumns
            && _measuredRowHeights.Count > 0)
        {
            rowHeights = _measuredRowHeights;
        }
        else
        {
            rowHeights = [];
            var rowHeight = 0d;
            var inRow = 0;

            foreach (UIElement child in InternalChildren)
            {
                if (child is null)
                {
                    continue;
                }

                child.Measure(new Size(itemWidth, double.PositiveInfinity));
                rowHeight = Math.Max(rowHeight, child.DesiredSize.Height);
                inRow++;

                if (inRow == columns)
                {
                    rowHeights.Add(rowHeight);
                    rowHeight = 0d;
                    inRow = 0;
                }
            }

            if (inRow > 0)
            {
                rowHeights.Add(rowHeight);
            }
        }

        var y = 0d;
        var col = 0;
        var rowIndex = 0;

        foreach (UIElement child in InternalChildren)
        {
            if (child is null)
            {
                continue;
            }

            var height = rowIndex < rowHeights.Count ? rowHeights[rowIndex] : child.DesiredSize.Height;
            var x = col * (itemWidth + Gap);

            child.Arrange(new Rect(x, y, itemWidth, height));

            col++;
            if (col == columns)
            {
                col = 0;
                y += height + Gap;
                rowIndex++;
            }
        }

        return finalSize;
    }

    /// <summary>
    /// Works out how many columns fit and how wide each one is.
    /// </summary>
    private (int Columns, double ItemWidth) ResolveColumns(double availableWidth)
    {
        var gap = Gap;
        var min = Math.Max(1d, MinItemWidth);

        if (double.IsInfinity(availableWidth) || double.IsNaN(availableWidth) || availableWidth <= 0)
        {
            return (1, min);
        }

        // n columns need n * min + (n - 1) * gap of space.
        var columns = (int)Math.Floor((availableWidth + gap) / (min + gap));
        columns = Math.Max(1, columns);

        // Never use more columns than there are children: an empty trailing cell
        // would make the visible items stretch past their natural width.
        var count = InternalChildren.Count;
        if (count > 0)
        {
            columns = Math.Min(columns, count);
        }

        var itemWidth = (availableWidth - gap * (columns - 1)) / columns;
        return (columns, Math.Max(min, itemWidth));
    }
}
