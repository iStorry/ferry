using Ferry.Core.Settings;
using Ferry.Core.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Ferry.App.Services;

/// <summary>A speed limit, as Downloads, the command box, Settings and a plugin's page change it: some to pick, and a way to give another.</summary>
public static class SpeedLimits
{
    private static readonly (string Words, string Value)[] Some =
        [("No limit", "0"), ("1 MB/s", "1M"), ("5 MB/s", "5M"), ("10 MB/s", "10M"), ("25 MB/s", "25M"), ("50 MB/s", "50M")];

    /// <summary>"10 MB/s", or "No limit": the one for everything.</summary>
    public static string Label(FerrySettings settings) => Label(settings, SettingKey.SpeedLimit);

    public static string Label(FerrySettings settings, SettingKey key) => Of(settings, key) is > 0 and var limit ? Units.Speed(limit) : "No limit";

    /// <summary>Whether it is a speed limit rather than another size.</summary>
    public static bool Is(SettingKey key) => key.Type == SettingType.Size && key.Name.EndsWith("_LIMIT", StringComparison.Ordinal);

    private static long Of(FerrySettings settings, SettingKey key) => SettingKey.TryParseSize(settings.Text(key), out var bytes) ? bytes : 0;

    /// <summary>The limits to pick from, the one in use marked.</summary>
    /// <param name="root">where to ask for another</param>
    /// <param name="changed">told once one was picked or given</param>
    public static void Fill(MenuFlyout menu, Func<XamlRoot?> root, AppServices app, SettingKey key, Action? changed = null)
    {
        menu.Items.Clear();
        foreach (var (words, value) in Some)
        {
            var item = new RadioMenuFlyoutItem { Text = words, GroupName = key.Name, IsChecked = SettingKey.TryParseSize(value, out var bytes) && bytes == Of(app.Settings, key) };
            item.Click += async (_, _) =>
            {
                await SetAsync(root(), app, value, key);
                changed?.Invoke();
            };
            menu.Items.Add(item);
        }
        menu.Items.Add(new MenuFlyoutSeparator());
        var other = new MenuFlyoutItem { Text = "Another…" };
        other.Click += async (_, _) =>
        {
            await AskAsync(root(), app, key);
            changed?.Invoke();
        };
        menu.Items.Add(other);
    }

    /// <summary>Whether the environment has set it, so it can't be changed here.</summary>
    public static bool IsLocked(FerrySettings settings) => settings[SettingKey.SpeedLimit].Source == SettingSource.Environment;

    /// <summary>Set it; what went wrong is said.</summary>
    /// <param name="value">as the setting takes it, such as 10M, or 0 for none</param>
    private static async Task SetAsync(XamlRoot? root, AppServices app, string value, SettingKey key)
    {
        try
        {
            app.Change(store => store.Set(key.Name, value));
        }
        catch (SettingsException e)
        {
            await Dialogs.ShowErrorAsync(root, "The speed limit wasn't changed", e.Message);
        }
    }

    /// <summary>Ask for a limit, in MB/s or as a size.</summary>
    public static async Task AskAsync(XamlRoot? root, AppServices app, SettingKey key)
    {
        var what = key == SettingKey.SpeedLimit ? "MB/s for all downloads together" : "MB/s";
        var answer = await Dialogs.AskAsync(root, key.Title, $"{what}, or a size such as 500K; 0 for none", "", "Set");
        if (answer is null)
            return;
        if (TryParse(answer, out _))
            await SetAsync(root, app, AsSize(answer), key);
        else
            await SayNotASpeedAsync(root, answer);
    }

    /// <summary>An answer to how fast: a bare number is in MB/s, whatever the culture; otherwise a size such as 500K.</summary>
    public static bool TryParse(string answer, out long bytes) => SettingKey.TryParseSize(AsSize(answer), out bytes);

    public static Task SayNotASpeedAsync(XamlRoot? root, string answer) =>
        Dialogs.ShowErrorAsync(root, "Not a speed", $"\"{answer}\" is not a speed such as 5 (MB/s) or 500K.");

    /// <summary>The answer as the setting takes it.</summary>
    private static string AsSize(string answer)
    {
        var text = answer.Trim();
        return double.TryParse(text, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var megabytes)
            ? FormattableString.Invariant($"{megabytes}M")
            : text;
    }
}
