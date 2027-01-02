using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Ferry.App.Services;

/// <summary>What a row is, at its start: an icon on a quiet square.</summary>
public sealed partial class IconTile : Grid
{
    private readonly FontIcon _icon = new() { Style = (Style)Application.Current.Resources["TileGlyphStyle"] };

    public IconTile()
    {
        Style = (Style)Application.Current.Resources["IconTileStyle"];
        Children.Add(_icon);
    }

    public string Glyph
    {
        get => _icon.Glyph;
        set => _icon.Glyph = value;
    }
}
