using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Foundation;

namespace Ferry.App.Services;

/// <summary>Its children in as many equal columns as fit, those of a row as tall as its tallest.</summary>
public sealed partial class TileGrid : Panel
{
    private const double Gap = 8;

    /// <summary>A column is at least this wide, unless there is less than that.</summary>
    public double LeastWidth { get; set; } = 340;

    protected override Size MeasureOverride(Size availableSize)
    {
        var width = double.IsFinite(availableSize.Width) ? availableSize.Width : LeastWidth;
        foreach (var child in Children)
            child.Measure(new Size(ColumnWidth(width), double.PositiveInfinity));
        var heights = RowHeights(width);
        return new Size(width, heights.Sum() + Gap * Math.Max(0, heights.Count - 1));
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var (columns, column, y) = (Columns(finalSize.Width), ColumnWidth(finalSize.Width), 0.0);
        foreach (var (row, height) in RowHeights(finalSize.Width).Index())
        {
            foreach (var (at, child) in Children.Skip(row * columns).Take(columns).Index())
                child.Arrange(new Rect(at * (column + Gap), y, column, height));
            y += height + Gap;
        }
        return finalSize;
    }

    private int Columns(double width)
    {
        var fit = Math.Clamp((int)((width + Gap) / (LeastWidth + Gap)), 1, Math.Max(1, Children.Count));
        return fit > 2 && Children.Count == fit + 1 ? fit - 1 : fit; // rather than one alone under a full row
    }

    private double ColumnWidth(double width) => Math.Max(0, (width - Gap * (Columns(width) - 1)) / Columns(width));

    private List<double> RowHeights(double width) => [.. Children.Chunk(Columns(width)).Select(row => row.Max(child => child.DesiredSize.Height))];
}
