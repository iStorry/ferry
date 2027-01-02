using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Foundation;

namespace Ferry.App.Services;

/// <summary>
/// The top of a page: its name, what finds something on it, what else there is to do with all of it, and the main one of those, in
/// that order. On a line while they fit; otherwise finding goes under the name, and the main one stays beside that.
/// </summary>
public sealed partial class PageTop : Panel
{
    private const double FindWidth = 240;
    private const double LeastFind = 160;
    private const double Gap = 8;
    private const double NameGap = 16;
    private const double LineGap = 12;

    private Rect[] _places = [];

    protected override Size MeasureOverride(Size availableSize)
    {
        _places = new Rect[Children.Count];
        foreach (var child in Children)
            child.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var (find, tools, main) = (At(1), At(2), At(3));
        var side = (find is null ? 0 : FindWidth + Gap) + Taken(tools) + Taken(main);
        var natural = Children.Count == 0 ? 0 : Children[0].DesiredSize.Width + NameGap + side;
        var width = double.IsFinite(availableSize.Width) ? availableSize.Width : natural;
        if (natural <= width || side == 0)
            return new Size(width, Line(0, width, named: true, [find, tools, main]));
        // in a narrow window: what goes beside the name is the main thing to do, or all there is if that is short enough
        var beside = main ?? (Children[0].DesiredSize.Width + NameGap + Taken(tools) <= width ? tools : null);
        var under = Line(0, width, named: true, [beside]) + LineGap;
        var rest = beside == tools ? null : tools;
        if (find is null && rest is null)
            return new Size(width, under - LineGap);
        if (find is null || rest is null || width - Taken(rest) >= LeastFind)
            return new Size(width, under + Line(under, width, named: false, [find, rest]));
        under += Line(under, width, named: false, [find]) + LineGap;
        return new Size(width, under + Line(under, width, named: false, [rest]));
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        foreach (var (child, place) in Children.Zip(_places))
            child.Arrange(place);
        return finalSize;
    }

    private UIElement? At(int index) => Children.Count > index && Children[index].Visibility == Visibility.Visible ? Children[index] : null;

    private static double Taken(UIElement? it) => it is null ? 0 : it.DesiredSize.Width + Gap;

    /// <summary>Puts these on a line from its right, and what is left of it goes to the name, or with no name there to what finds.</summary>
    /// <returns>how high the line is</returns>
    private double Line(double y, double width, bool named, UIElement?[] these)
    {
        var right = width;
        var high = 0.0;
        List<(UIElement It, double X, double Width)> placed = [];
        foreach (var it in these.Reverse().OfType<UIElement>())
        {
            var finds = Children.IndexOf(it) == 1;
            var wide = Math.Max(0, !finds ? Math.Min(it.DesiredSize.Width, right) : named ? FindWidth : right);
            if (finds)
                it.Measure(new Size(wide, double.PositiveInfinity));
            var x = named || finds ? right - wide : 0; // alone on a line, it starts where the page does
            placed.Add((it, x, wide));
            high = Math.Max(high, it.DesiredSize.Height);
            right = x - Gap;
        }
        if (named && Children.Count > 0)
        {
            var wide = Math.Max(0, placed.Count > 0 ? right + Gap - NameGap : width);
            Children[0].Measure(new Size(wide, double.PositiveInfinity));
            placed.Add((Children[0], 0, wide));
            high = Math.Max(high, Children[0].DesiredSize.Height);
        }
        foreach (var (it, x, wide) in placed)
            _places[Children.IndexOf(it)] = new Rect(x, y, wide, high);
        return high;
    }
}
