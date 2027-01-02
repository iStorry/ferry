using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Foundation;

namespace Ferry.App.Services;

/// <summary>Cards that belong together, as the rows of one card: each gives up its own edge, and has a line over it but the first.</summary>
public sealed partial class CardGroup : StackPanel
{
    private static readonly Style First = (Style)Application.Current.Resources["GroupFirstRowStyle"];
    private static readonly Style Next = (Style)Application.Current.Resources["GroupRowStyle"];

    public CardGroup() => Style = (Style)Application.Current.Resources["CardGroupStyle"];

    // here, as a panel isn't told what comes and goes in it, or is hidden
    protected override Size MeasureOverride(Size availableSize)
    {
        var style = First;
        foreach (var row in Children.OfType<Border>().Where(row => row.Visibility == Visibility.Visible))
        {
            if (row.Style != style)
                row.Style = style;
            style = Next;
        }
        return base.MeasureOverride(availableSize);
    }
}
