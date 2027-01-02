using System.Text;
using Ferry.App.Services;
using Ferry.Core.Settings;
using Ferry.Core.Sites;
using Ferry.Plugins.BrowserLink;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;

namespace Ferry.App.Pages;

/// <summary>
/// A plugin's page, opened with the plugin: its switch, what it reads, its secrets, which are only ever written or removed here,
/// its settings from its part of the table, and what it can't do yet.
/// </summary>
public sealed partial class PluginOptionsPage : Page
{
    private readonly AppServices _app = App.Services;
    private readonly SettingRows _rows;
    private SitePlugin? _plugin;

    public PluginOptionsPage()
    {
        InitializeComponent();
        _rows = new SettingRows(_app, Header.ShowProblem, Build);
        // an update found while the page is open shows on it
        Loaded += (_, _) => _app.PluginUpdates.Changed += Build;
        Unloaded += (_, _) => _app.PluginUpdates.Changed -= Build;
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        _plugin = e.Parameter as SitePlugin;
        Header.OpenedIn(this, Back);
        Build();
    }

    private void Build()
    {
        if (_plugin is not { } plugin || PluginCatalog.Find(plugin.Name) is not { } card)
            return;
        _rows.Building = true;
        var on = plugin.IsOn(_app.Settings);
        var locked = _app.Settings[plugin.Enabled].Source == SettingSource.Environment;
        Header.Title = plugin.Name;
        Header.Glyph = card.Glyph;
        Header.What = plugin.Enabled.Help;
        Header.ShowOn(on);
        Header.Toggle.IsOn = on;
        Header.Toggle.IsEnabled = !locked;

        List<UIElement> facts = [];
        var needs = on && plugin.Secrets.Count > 0 && !plugin.Secrets.Any(secret => _app.Secrets.Has(secret.Name));
        if (needs)
            facts.Add(Pill.Make($"Needs its {plugin.Secrets[0].Title}", ActualTheme, ThemeBrushes.Caution, "\uE8D7"));
        if (locked)
            facts.Add(Pill.Make($"Set by {plugin.Enabled.Name}", ActualTheme));
        Header.ShowFacts(facts);

        KeyRows.Children.Clear();
        if (plugin == BrowserLinkPlugin.Plugin)
            KeyRows.Children.Add(ExtensionCard());
        foreach (var secret in plugin.Secrets)
            KeyRows.Children.Add(SecretCard(secret));
        KeysGroup.Visibility = Shown(KeyRows.Children.Count > 0);

        Rows.Children.Clear();
        foreach (var key in plugin.Options)
            Rows.Children.Add(_rows.AdvancedRow(key));
        OptionsGroup.Visibility = Shown(plugin.Options.Count > 0);

        Notes.Children.Clear();
        if (card.Reads.Count > 0)
            Notes.Children.Add(SettingRows.Card("\uE774", "Works with", string.Join(", ", card.Reads)));
        if (card.Limits.Count > 0)
            Notes.Children.Add(SettingRows.Card("\uE946", "Good to know", string.Join(' ', card.Limits)));
        Notes.Visibility = Shown(Notes.Children.Count > 0);

        InstalledRows.Children.Clear();
        if (_app.Installed.Find(plugin) is { } installed)
            InstalledRows.Children.Add(InstalledCard(installed));
        InstalledGroup.Visibility = Shown(InstalledRows.Children.Count > 0);
        _rows.Building = false;
    }

    private static Visibility Shown(bool show) => show ? Visibility.Visible : Visibility.Collapsed;

    private async void OnToggled(object sender, RoutedEventArgs e)
    {
        if (_rows.Building || _plugin is not { } plugin)
            return;
        await PluginSwitch.ToggleAsync(XamlRoot, _app, plugin, plugin.Enabled.Help, Header.Toggle.IsOn);
        Build(); // the switch as the plugin is, also when the dialog was cancelled
    }

    private Border SecretCard(PluginSecret secret)
    {
        var saved = _app.Secrets.Has(secret.Name);
        var box = new PasswordBox { Width = 200, PlaceholderText = saved ? "Saved. Type to replace it" : "Not set" };
        var soft = (Style)Application.Current.Resources["SoftRowPillStyle"];
        var save = new Button { Content = "Save", Style = soft };
        save.Click += (_, _) =>
        {
            if (box.Password.Trim() is { Length: > 0 } value)
                ChangeSecret(() => _app.Secrets.Save(secret.Name, Encoding.UTF8.GetBytes(value)));
        };
        var remove = new Button { Content = "Remove", Visibility = Shown(saved), Style = soft };
        remove.Click += (_, _) => ChangeSecret(() => _app.Secrets.Delete(secret.Name));
        var controls = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        controls.Children.Add(box);
        controls.Children.Add(save);
        controls.Children.Add(remove);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(box, secret.Title);
        return SettingRows.Card("\uE8D7", secret.Title, secret.Help, controls);
    }

    /// <summary>Whose an installed plugin is, how it does on the server, where a newer one is looked for, and the ways to update it and take it off.</summary>
    private Border InstalledCard(InstalledPlugin installed)
    {
        var (manifest, package) = (installed.Stored.Manifest, installed.Stored.Package);
        var signed = package.SignedBy is { } signer ? $"signed by key {signer[..16]}" : "not signed";
        var onServer = _app.Queue.ServerPlugins.FirstOrDefault(plugin => plugin.Id == manifest.Id)?.Problem is { } problem
            ? $" Your server couldn't run it: {problem}"
            : "";
        var source = PluginUpdates.Source(installed);
        var updates = source is null ? " No updates are looked for, as it didn't come from a GitHub release."
            : $" Updates are looked for among the releases of {source.Owner}/{source.Repo}.";

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        if (_app.PluginUpdates.For(installed) is { } update)
        {
            var get = new Button { Content = $"Update to {update.Version}", Style = (Style)Application.Current.Resources["InkPillStyle"] };
            get.Click += async (_, _) =>
            {
                if (await PluginInstall.UpdateAsync(XamlRoot, _app, update))
                    App.Window?.ShowPlugin(manifest.Name);
            };
            buttons.Children.Add(get);
        }
        if (source is not null && _app.Secrets.Has(source.TokenSecret))
        {
            var forget = new Button { Content = "Forget token", Style = (Style)Application.Current.Resources["SoftRowPillStyle"] };
            ToolTipService.SetToolTip(forget, $"Remove the GitHub access token kept for {source.Owner}/{source.Repo}. Ferry asks for one again at the next update.");
            forget.Click += (_, _) => ChangeSecret(() => _app.Secrets.Delete(source.TokenSecret));
            buttons.Children.Add(forget);
        }
        var remove = new Button { Content = "Remove", Style = (Style)Application.Current.Resources["SoftRowPillStyle"] };
        remove.Click += async (_, _) =>
        {
            if (await PluginInstall.RemoveAsync(XamlRoot, _app, installed))
                App.Window?.ShowPlugins();
        };
        buttons.Children.Add(remove);
        return SettingRows.Card("\uEA86", $"Version {manifest.Version}, by {manifest.Publisher}", $"It runs on your server, never on this PC. It is {signed}.{updates}{onServer}", buttons);
    }

    /// <summary>What uses a secret reads it when the settings are read, so they are read again.</summary>
    private void ChangeSecret(Action change)
    {
        try
        {
            change();
            _app.Reload();
            Build();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Header.ShowProblem("That wasn't saved", e.Message);
        }
    }

    /// <summary>Browsers only take an extension from the user, so this says how, and shows where it is.</summary>
    private static Border ExtensionCard()
    {
        var folder = Path.Combine(AppContext.BaseDirectory, "extension");
        var open = new Button { Content = "Show folder", Style = (Style)Application.Current.Resources["SoftRowPillStyle"] };
        ButtonIcon.SetGlyph(open, "\uE838");
        open.Click += (_, _) => System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(folder) { UseShellExecute = true })?.Dispose();
        return SettingRows.Card("\uEA86", "The extension",
            "In Chrome or Edge: open the extensions page, turn on developer mode, choose Load unpacked, and pick this folder. Then right-click a link.", open);
    }

    private void OnSizeChanged(object sender, SizeChangedEventArgs e) => PageEdges.Under(Back, PageLayout, e.NewSize.Width);
}
