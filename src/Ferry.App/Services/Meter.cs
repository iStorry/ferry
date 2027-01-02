using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Ferry.App.Services;

/// <summary>How much of something there is, as a slim line: under a figure, or beside how far some steps have come.</summary>
public sealed partial class Meter : Grid
{
    private readonly Level _level = new() { IsLine = true };

    public Meter()
    {
        Style = (Style)Application.Current.Resources["MeterStyle"];
        Children.Add(_level);
    }

    /// <summary>From 0 to 1, and held there.</summary>
    public double Share
    {
        get => _level.Share;
        set => _level.Share = value;
    }

    /// <summary>In amber: this much is worth a look.</summary>
    public bool Warns
    {
        get => _level.Warns;
        set => _level.Warns = value;
    }
}
