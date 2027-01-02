using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Foundation;

namespace Ferry.App.Services;

/// <summary>Its children under each other, as a StackPanel has them; when they don't all fit, the list among them gets shorter and scrolls.</summary>
public sealed partial class SidePanel : Panel
{
    // about two rows: shorter than that, a list is no use
    private const double ShortestList = 66;

    public double Spacing { get; set; }

    protected override Size MeasureOverride(Size availableSize)
    {
        var rest = 0.0;
        foreach (var child in Children.Where(child => child is not ListViewBase))
        {
            child.Measure(new Size(availableSize.Width, double.PositiveInfinity));
            rest += HeightOf(child);
        }
        foreach (var list in Children.OfType<ListViewBase>())
        {
            list.Measure(new Size(availableSize.Width, Math.Max(ShortestList, availableSize.Height - rest - Spacing)));
            rest += HeightOf(list);
        }
        return new Size(Children.Select(child => child.DesiredSize.Width).DefaultIfEmpty().Max(), Math.Max(0, rest - Spacing));
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var y = 0.0;
        foreach (var child in Children)
        {
            child.Arrange(new Rect(0, y, finalSize.Width, child.DesiredSize.Height));
            y += HeightOf(child);
        }
        return finalSize;
    }

    /// <summary>What a child takes, with the space after it; nothing when it isn't shown.</summary>
    private double HeightOf(UIElement child) => child.Visibility == Visibility.Visible ? child.DesiredSize.Height + Spacing : 0;
}
