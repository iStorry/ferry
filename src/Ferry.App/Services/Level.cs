using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Ferry.App.Services;

/// <summary>What fills a card from its left as far as something has come: a wash behind the card's words.</summary>
public sealed partial class Level : Grid
{
    private readonly ColumnDefinition _filled = new() { Width = new GridLength(0, GridUnitType.Star) };
    private readonly ColumnDefinition _rest = new() { Width = new GridLength(1, GridUnitType.Star) };
    private readonly Border _fill = new();

    public Level()
    {
        ColumnDefinitions.Add(_filled);
        ColumnDefinitions.Add(_rest);
        Children.Add(_fill);
        IsHitTestVisible = false;
        Warns = false;
    }

    /// <summary>How full, from 0 to 1 and held there.</summary>
    public double Share
    {
        get;
        set
        {
            field = Math.Clamp(value, 0, 1);
            _filled.Width = new GridLength(field, GridUnitType.Star);
            _rest.Width = new GridLength(1 - field, GridUnitType.Star);
        }
    }

    /// <summary>In amber: this full is worth a look.</summary>
    public bool Warns
    {
        get;
        set
        {
            field = value;
            _fill.Style = (Style)Application.Current.Resources[value ? "LevelWarnsStyle" : "LevelFillStyle"]; // a style, so it follows the theme
        }
    }
}
