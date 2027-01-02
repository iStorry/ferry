using System.Runtime.InteropServices;

namespace Ferry.App.Services;

/// <summary>A window that is there for everything but the eye: shown as far as its content knows, and not on screen or in the taskbar.</summary>
public static partial class Cloak
{
    private const uint CloakAttribute = 13; // DWMWA_CLOAK

    public static void Set(nint window, bool cloaked)
    {
        var value = cloaked ? 1 : 0;
        _ = DwmSetWindowAttribute(window, CloakAttribute, in value, sizeof(int));
    }

    [LibraryImport("dwmapi.dll")]
    private static partial int DwmSetWindowAttribute(nint window, uint attribute, in int value, int size);
}
