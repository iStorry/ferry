using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Foundation;

namespace Ferry.App.Services;

/// <summary>Words and what goes with them: beside each other, or with no room for that, the second under the first.</summary>
public sealed partial class CardRow : Panel
{
    // the words get at least this much beside the rest
    private const double LeastWords = 200;
    private const double Gap = 16;
    private const double LineGap = 10;

    private bool _stacked;

    protected override Size MeasureOverride(Size availableSize)
    {
        if (Children.Count == 0)
            return default;
        var words = Children[0];
        var rest = Children.Count > 1 ? Children[1] : null;
        rest?.Measure(new Size(availableSize.Width, double.PositiveInfinity));
        var taken = rest is { DesiredSize.Width: > 0 } ? rest.DesiredSize.Width + Gap : 0;
        _stacked = taken > 0 && availableSize.Width - taken < LeastWords;
        words.Measure(new Size(Math.Max(0, _stacked ? availableSize.Width : availableSize.Width - taken), double.PositiveInfinity));
        var under = rest?.DesiredSize.Height ?? 0;
        var width = double.IsFinite(availableSize.Width) ? availableSize.Width : words.DesiredSize.Width + taken;
        return new Size(width, _stacked ? words.DesiredSize.Height + LineGap + under : Math.Max(words.DesiredSize.Height, under));
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        if (Children.Count == 0)
            return finalSize;
        var words = Children[0];
        var rest = Children.Count > 1 ? Children[1] : null;
        var side = _stacked ? 0 : rest?.DesiredSize.Width ?? 0;
        words.Arrange(new Rect(0, 0, Math.Max(0, finalSize.Width - (side > 0 ? side + Gap : 0)), _stacked ? words.DesiredSize.Height : finalSize.Height));
        rest?.Arrange(_stacked
            ? new Rect(0, words.DesiredSize.Height + LineGap, Math.Min(finalSize.Width, rest.DesiredSize.Width), rest.DesiredSize.Height)
            : new Rect(finalSize.Width - side, 0, side, finalSize.Height));
        return finalSize;
    }
}
