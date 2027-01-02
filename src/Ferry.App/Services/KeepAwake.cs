using System.Runtime.InteropServices;

namespace Ferry.App.Services;

/// <summary>
/// Keeps this PC from going to sleep by itself while files come to it; the screen may still turn off. Windows holds what was
/// asked for the thread that asked, so it is always the UI's, and lets go of it when Ferry ends.
/// </summary>
public static partial class KeepAwake
{
    private const uint Continuous = 0x80000000;
    private const uint SystemRequired = 0x1;

    private static bool s_awake;

    /// <summary>Stay awake, or no longer. Called on the UI thread, as often as anything may have changed.</summary>
    public static void Follow(bool awake)
    {
        if (awake != s_awake && SetThreadExecutionState(awake ? Continuous | SystemRequired : Continuous) != 0)
            s_awake = awake;
    }

    [LibraryImport("kernel32.dll")]
    private static partial uint SetThreadExecutionState(uint state);
}
