using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Ferry.App.Services;

/// <summary>How far a page's content stays from its edges, which come in when the window is narrow.</summary>
public static class PageEdges
{
    /// <summary>Narrower than this, a page is laid out for a narrow window.</summary>
    public const double NarrowWidth = 640;

    private const double BackPadding = 12; // the button's own, which hangs outside the edge
    private const double BackGap = 4; // kept clear on each side of where the page goes under it

    public static Thickness For(double width) =>
        (Thickness)Application.Current.Resources[width < NarrowWidth ? "NarrowPagePadding" : "PagePadding"];

    /// <summary>Where the way back is: over what scrolls.</summary>
    public static Thickness Back(double width)
    {
        var edges = For(width);
        return new Thickness(edges.Left - BackPadding, edges.Top, 0, BackGap);
    }

    /// <summary>A page whose content scrolls under its way back, or to the top when it has none.</summary>
    public static void Under(Button back, StackPanel content, double width)
    {
        var edges = For(width);
        back.Margin = Back(width);
        content.Padding = back.Visibility == Visibility.Visible ? new Thickness(edges.Left, BackGap, edges.Right, edges.Bottom) : edges;
    }
}
