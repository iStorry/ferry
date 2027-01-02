using Ferry.Core.Settings;
using Microsoft.UI.Xaml;
using Windows.UI;
using Windows.UI.ViewManagement;

namespace Ferry.App.Services;

/// <summary>
/// The colour for what is moving (the Accent setting). WinUI takes its accent colours from these resources: the dark theme
/// reads the Light shades and the light theme the Dark ones, so each shade only needs the colour for its theme.
/// </summary>
public static class Accent
{
    /// <summary>The Accent setting's value that follows Windows.</summary>
    public const string AsWindows = "Windows";

    // how much of Windows' own accent is in its wash: text stays readable on any of them
    private const double WindowsWash = 0.35;

    private static readonly Dictionary<string, (Color OnLight, Color OnDark)> Colors = new(StringComparer.Ordinal)
    {
        ["Tide"] = (Color.FromArgb(0xFF, 0x0A, 0x7F, 0x72), Color.FromArgb(0xFF, 0x4F, 0xDC, 0xC4)),
        ["Signal"] = (Color.FromArgb(0xFF, 0xC9, 0x48, 0x0F), Color.FromArgb(0xFF, 0xFF, 0x8C, 0x52)),
        ["Iris"] = (Color.FromArgb(0xFF, 0x5B, 0x57, 0xD9), Color.FromArgb(0xFF, 0xA3, 0xA1, 0xFF)),
    };

    // the same colours as what fills a row, under its text
    private static readonly Dictionary<string, (Color OnLight, Color OnDark)> Washes = new(StringComparer.Ordinal)
    {
        ["Tide"] = (Color.FromArgb(0xFF, 0xA9, 0xE3, 0xD8), Color.FromArgb(0xFF, 0x12, 0x57, 0x4F)),
        ["Signal"] = (Color.FromArgb(0xFF, 0xF9, 0xCD, 0xB5), Color.FromArgb(0xFF, 0x6B, 0x31, 0x12)),
        ["Iris"] = (Color.FromArgb(0xFF, 0xCF, 0xCE, 0xFF), Color.FromArgb(0xFF, 0x3B, 0x38, 0x8A)),
    };

    private static readonly string[] LightShades = ["SystemAccentColorLight1", "SystemAccentColorLight2", "SystemAccentColorLight3"];
    private static readonly string[] DarkShades = ["SystemAccentColorDark1", "SystemAccentColorDark2", "SystemAccentColorDark3"];
    private static readonly UISettings Windows = new();

    private static string _current = "";

    /// <summary>What to show for a choice, and what it is saved as.</summary>
    public static IReadOnlyList<string> Names { get; } = [.. Colors.Keys, AsWindows];

    /// <summary>The colour itself, in a theme.</summary>
    public static Color ColorOf(string name, bool dark) => Colors.TryGetValue(name, out var pair)
        ? dark ? pair.OnDark : pair.OnLight
        : Windows.GetColorValue(dark ? UIColorType.AccentLight2 : UIColorType.AccentDark1);

    /// <summary>The colour in use, in a theme.</summary>
    public static Color Current(bool dark) => ColorOf(_current, dark);

    /// <summary>What fills a row as far as its file has come, for the colour in use; <paramref name="card"/> is what it is over.</summary>
    public static Color Wash(bool dark, Color card)
    {
        if (Washes.TryGetValue(_current, out var pair))
            return dark ? pair.OnDark : pair.OnLight;
        return ThemeBrushes.Mix(card, Current(dark), WindowsWash);
    }

    /// <summary>Use the choice in the settings; true when that changed what is in use, which the window has to draw again.</summary>
    public static bool Apply(FerrySettings settings)
    {
        var name = settings.Text(SettingKey.Accent);
        if (name == _current)
            return false;
        var first = _current.Length == 0;
        _current = name;
        var resources = Application.Current.Resources;
        if (Colors.TryGetValue(name, out var pair))
        {
            resources["SystemAccentColor"] = pair.OnDark;
            foreach (var shade in LightShades)
                resources[shade] = pair.OnDark;
            foreach (var shade in DarkShades)
                resources[shade] = pair.OnLight;
        }
        else
        {
            foreach (var shade in LightShades.Concat(DarkShades).Append("SystemAccentColor"))
                resources.Remove(shade);
        }
        ThemeBrushes.AccentChanged();
        resources["FerryWashOnLight"] = ThemeBrushes.ColorOf(ThemeBrushes.Wash, dark: false);
        resources["FerryWashOnDark"] = ThemeBrushes.ColorOf(ThemeBrushes.Wash, dark: true);
        return !first;
    }
}
