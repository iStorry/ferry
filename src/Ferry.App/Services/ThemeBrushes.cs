using System.Runtime.InteropServices;
using Microsoft.UI;
using Microsoft.UI.System;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Windows.UI;
using Windows.UI.ViewManagement;

namespace Ferry.App.Services;

/// <summary>
/// The design's colours code needs to pick (a row's state), for a given theme. {ThemeResource} isn't available to code, and
/// looking the keys up in Application resources answers for the app's startup theme rather than a theme pinned in Settings
/// since, so the values (those of Styles.xaml) live here too; the accent comes from <see cref="Accent"/>. In high contrast the
/// system's colours decide instead: no theme is pinned then, so the resources are the right answer.
/// </summary>
public static class ThemeBrushes
{
    public const string Accent = "AccentTextFillColorPrimaryBrush";
    public const string Caution = "SystemFillColorCautionBrush";
    public const string Critical = "SystemFillColorCriticalBrush";
    public const string Primary = "TextFillColorPrimaryBrush";
    public const string Secondary = "TextFillColorSecondaryBrush";
    public const string Tertiary = "TextFillColorTertiaryBrush";
    public const string Subtle = "SubtleFillColorSecondaryBrush";
    public const string Card = "CardBackgroundFillColorDefaultBrush";
    public const string CardStroke = "DividerStrokeColorDefaultBrush";

    /// <summary>What fills a row as far as its file has come, and the same of one that is paused.</summary>
    public const string Wash = "FerryWashBrush";
    public const string StillWash = "FerryStillWashBrush";

    /// <summary>Behind what waits for the user, and behind a problem.</summary>
    public const string HoldWash = "FerryHoldWashBrush";
    public const string BadWash = "FerryBadWashBrush";

    private static readonly Dictionary<string, (Color Light, Color Dark)> Colors = new()
    {
        [Caution] = (Color.FromArgb(0xFF, 0x7A, 0x4B, 0x04), Color.FromArgb(0xFF, 0xEB, 0xC0, 0x6A)),
        [Critical] = (Color.FromArgb(0xFF, 0xA8, 0x28, 0x1C), Color.FromArgb(0xFF, 0xFF, 0xB0, 0xA6)),
        [Primary] = (Color.FromArgb(0xFF, 0x10, 0x19, 0x1D), Color.FromArgb(0xFF, 0xF0, 0xF5, 0xF6)),
        [Secondary] = (Color.FromArgb(0xFF, 0x4D, 0x5A, 0x61), Color.FromArgb(0xFF, 0xB9, 0xC6, 0xCB)),
        [Tertiary] = (Color.FromArgb(0xFF, 0x5F, 0x6E, 0x75), Color.FromArgb(0xFF, 0x8E, 0x9C, 0xA2)),
        [Subtle] = (Color.FromArgb(0x0E, 0x10, 0x19, 0x1D), Color.FromArgb(0x0E, 0xF0, 0xF5, 0xF6)),
        [Card] = (Color.FromArgb(0xFF, 0xFF, 0xFF, 0xFF), Color.FromArgb(0xFF, 0x1B, 0x22, 0x25)),
        [CardStroke] = (Color.FromArgb(0x1A, 0x10, 0x19, 0x1D), Color.FromArgb(0x1A, 0xF0, 0xF5, 0xF6)),
        [StillWash] = (Color.FromArgb(0xFF, 0xE3, 0xE8, 0xEA), Color.FromArgb(0xFF, 0x2A, 0x33, 0x37)),
        [HoldWash] = (Color.FromArgb(0xFF, 0xF4, 0xDD, 0xB0), Color.FromArgb(0xFF, 0x57, 0x42, 0x18)),
        [BadWash] = (Color.FromArgb(0xFF, 0xF9, 0xD5, 0xCE), Color.FromArgb(0xFF, 0x5C, 0x26, 0x20)),
    };

    private static readonly Dictionary<(string, bool), SolidColorBrush> Cache = [];
    private static volatile bool _highContrast = new AccessibilitySettings().HighContrast;
    private static ThemeSettings? _system; // kept, as dropping it would end its events

    /// <summary>The system's high contrast went on or off, or to other colours: on the UI thread, for what is drawn in them to be drawn again.</summary>
    public static event Action? ContrastChanged;

    public static bool HighContrast => _highContrast;

    public static Brush Get(string key, ElementTheme theme)
    {
        if (_highContrast)
            return (Brush)Application.Current.Resources[key];
        var dark = theme == ElementTheme.Dark;
        if (Cache.TryGetValue((key, dark), out var cached))
            return cached;
        return Cache[(key, dark)] = new SolidColorBrush(ColorOf(key, dark));
    }

    /// <summary>A colour of the design's, in a theme.</summary>
    public static Color ColorOf(string key, bool dark) => key switch
    {
        Accent => Services.Accent.Current(dark),
        Wash => Services.Accent.Wash(dark, ColorOf(Card, dark)),
        _ => Colors.TryGetValue(key, out var pair) ? (dark ? pair.Dark : pair.Light) : Microsoft.UI.Colors.Gray,
    };

    /// <summary><paramref name="under"/>, this much of the way to <paramref name="over"/>.</summary>
    public static Color Mix(Color under, Color over, double amount)
    {
        byte Part(byte from, byte to) => (byte)(from + (to - from) * amount);
        return Color.FromArgb(0xFF, Part(under.R, over.R), Part(under.G, over.G), Part(under.B, over.B));
    }

    /// <summary>The accent setting changed: what was handed out before is the old colour.</summary>
    public static void AccentChanged()
    {
        foreach (var key in new[] { Accent, Wash })
        {
            Cache.Remove((key, false));
            Cache.Remove((key, true));
        }
    }

    /// <summary>
    /// Follow the system's high contrast from now on, through a window of the app's: AccessibilitySettings has its event
    /// only for a UWP window. Without it the colours are right from the next start, so a failure here doesn't stop this one.
    /// </summary>
    public static void FollowHighContrast(WindowId window)
    {
        try
        {
            _system = ThemeSettings.CreateForWindowId(window);
            _system.Changed += (settings, _) =>
            {
                _highContrast = settings.HighContrast;
                App.Window?.DispatcherQueue.TryEnqueue(() => ContrastChanged?.Invoke());
            };
        }
        catch (COMException e)
        {
            CrashLog.Write("following high contrast", e);
        }
    }
}
