using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace Ferry.App.Services;

/// <summary>What a row is, at its start: an icon on a quiet square, or on one in the accent when what it is of is on.</summary>
public sealed partial class IconTile : Grid
{
    private readonly FontIcon _icon = new() { Style = (Style)Application.Current.Resources["TileGlyphStyle"] };

    public IconTile()
    {
        Style = (Style)Application.Current.Resources["IconTileStyle"];
        Children.Add(_icon);
    }

    /// <summary>In the accent, or quiet.</summary>
    public void ShowOn(bool on, ElementTheme theme) =>
        (Ground, Tone) = on ? (ThemeBrushes.Get(ThemeBrushes.Wash, theme), ThemeBrushes.Get(ThemeBrushes.Accent, theme)) : (null, null);

    /// <summary>In amber: it waits for something.</summary>
    public void ShowWaits(ElementTheme theme) =>
        (Ground, Tone) = (ThemeBrushes.Get(ThemeBrushes.HoldWash, theme), ThemeBrushes.Get(ThemeBrushes.Caution, theme));

    /// <summary>In coral: something is wrong with it.</summary>
    public void ShowProblem(ElementTheme theme) =>
        (Ground, Tone) = (ThemeBrushes.Get(ThemeBrushes.BadWash, theme), ThemeBrushes.Get(ThemeBrushes.Critical, theme));

    public string Glyph
    {
        get => _icon.Glyph;
        set => _icon.Glyph = value;
    }

    /// <summary>A tile of another size than a row's, with its icon and corners to match.</summary>
    public double Size
    {
        get => Width;
        set
        {
            Width = Height = value;
            CornerRadius = new CornerRadius(Math.Round(value * 0.3));
            _icon.FontSize = Math.Round(value * 0.43);
        }
    }

    /// <summary>The icon in a colour of its own; null for the quiet one.</summary>
    public Brush? Tone
    {
        get;
        set
        {
            field = value;
            if (value is null)
                _icon.ClearValue(IconElement.ForegroundProperty);
            else
                _icon.Foreground = value;
        }
    }

    /// <summary>The square in a colour of its own; null for the quiet one.</summary>
    public Brush? Ground
    {
        get;
        set
        {
            field = value;
            if (value is null)
                ClearValue(BackgroundProperty);
            else
                Background = value;
        }
    }
}
