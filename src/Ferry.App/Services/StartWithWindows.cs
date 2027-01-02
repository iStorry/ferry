using Microsoft.Win32;

namespace Ferry.App.Services;

/// <summary>
/// Ferry among what Windows starts when this user signs in: a value under the user's own Run key, which Windows' Startup apps
/// list shows too, and can turn off by itself.
/// </summary>
public static class StartWithWindows
{
    /// <summary>On the command line when Windows starts it: no window, only the icon in the notification area.</summary>
    public const string Argument = "--in-tray";

    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = Core.Product.Name; // the setup removes it by this name (installer/ferry.iss)

    /// <summary>
    /// As the setting says. On, it is this copy that starts, also after it was moved. Off, only this copy's own value goes:
    /// another copy, an installed one beside a build say, has its own settings.
    /// </summary>
    /// <exception cref="UnauthorizedAccessException">the registry can't be written</exception>
    /// <exception cref="IOException">the registry can't be written</exception>
    /// <exception cref="System.Security.SecurityException">the registry can't be written</exception>
    public static void Follow(bool on)
    {
        if (Environment.ProcessPath is not { } program)
            return;
        var wanted = $"\"{program}\" {Argument}";
        using var run = Registry.CurrentUser.CreateSubKey(RunKey);
        var there = run.GetValue(ValueName) as string;
        if (on && there != wanted)
            run.SetValue(ValueName, wanted);
        else if (!on && string.Equals(there, wanted, StringComparison.OrdinalIgnoreCase))
            run.DeleteValue(ValueName, throwOnMissingValue: false);
    }
}
