using Ferry.App.Services;
using Ferry.Core.Settings;
using Ferry.Core.Sites;
using Ferry.Plugins.Server;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Navigation;

namespace Ferry.App.Pages;

/// <summary>
/// The plugins there is a choice about, as tiles grouped by what each is for, found by name or site, each with its switch; then
/// what is built in, as one. Each opens its page in this one's place.
/// </summary>
public sealed partial class PluginsPage : Page
{
    private readonly AppServices _app = App.Services;
    private readonly Dictionary<string, Button> _tiles = [];
    private readonly Dictionary<string, LabeledSwitch> _switches = [];
    private bool _building;
    private string? _open; // asked for by name: it opens once the page is there
    private PluginTab _tab = PluginTab.All;

    public PluginsPage()
    {
        InitializeComponent();
        Loaded += (_, _) =>
        {
            _app.SettingsChanged += Build;
            _app.Queue.StatusChanged += Build;
            _app.PluginUpdates.Changed += Build;
            _ = _app.PluginUpdates.CheckAsync();
            AddButton.Visibility = _app.IsDecoy ? Visibility.Collapsed : Visibility.Visible;
            Build();
            if (_open is { } name)
                Open(name);
            _open = null;
        };
        Unloaded += (_, _) =>
        {
            _app.SettingsChanged -= Build;
            _app.Queue.StatusChanged -= Build;
            _app.PluginUpdates.Changed -= Build;
        };
        ActualThemeChanged += (_, _) => Build();
    }

    /// <summary>Opened at a plugin, or at the list. Back from a plugin means the list.</summary>
    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        if (e.Parameter is string name && e.NavigationMode != NavigationMode.Back)
            _open = name;
    }

    private void Build()
    {
        _building = true;
        // the tiles are made again: the one with the focus gets it back
        var focused = XamlRoot is null ? null : FocusManager.GetFocusedElement(XamlRoot);
        var (onSwitch, onTile) = (_switches.FirstOrDefault(row => focused is ToggleSwitch it && row.Value.Holds(it)).Key, _tiles.FirstOrDefault(row => ReferenceEquals(row.Value, focused)).Key);
        _switches.Clear();
        _tiles.Clear();
        var words = FindBox.Text.Trim();
        var all = PluginCatalog.All;
        var on = all.Count(card => PluginCatalog.IsOn(card, _app.Settings));
        AllTab.Content = $"All  {all.Count}";
        OnlyOnTab.Content = $"On  {on}";
        OnlyOffTab.Content = $"Off  {all.Count - on}";
        List.Children.Clear();
        foreach (var group in all.Where(card => Wanted(card, words)).GroupBy(card => card.Group))
        {
            var tiles = new TileGrid();
            foreach (var card in group)
                tiles.Children.Add(Tile(card));
            AddGroup(group.Key switch
            {
                PluginGroup.Links => "Links it can read",
                PluginGroup.Around => "Around your downloads",
                _ => "Where downloads run",
            }, tiles);
        }
        if (BuiltInWanted(words))
            AddGroup("Part of Ferry", BuiltInTile());
        if (List.Children.Count == 0)
            List.Children.Add(Note(words.Length > 0 ? $"No plugin reads \"{words}\". Ferry tries any link as a plain download." : "No plugin matches that."));
        foreach (var problem in _app.Installed.Problems)
            List.Children.Add(Note($"An installed plugin can't be used. {problem}"));
        if (onSwitch is not null && _switches.TryGetValue(onSwitch, out var toggle))
            DispatcherQueue.TryEnqueue(() => toggle.Focus(FocusState.Programmatic)); // once it is there
        else if (onTile is not null && _tiles.TryGetValue(onTile, out var tile))
            DispatcherQueue.TryEnqueue(() => tile.Focus(FocusState.Programmatic));
        _building = false;
    }

    private void AddGroup(string title, FrameworkElement tiles)
    {
        List.Children.Add(new TextBlock { Text = title, Style = (Style)Application.Current.Resources["SectionHeaderStyle"] });
        List.Children.Add(tiles);
    }

    private bool Wanted(PluginCard card, string words)
    {
        var on = PluginCatalog.IsOn(card, _app.Settings);
        if ((_tab == PluginTab.On && !on) || (_tab == PluginTab.Off && on))
            return false;
        return words.Length == 0 || $"{card.Name} {card.What} {string.Join(' ', card.Reads)}".Contains(words, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>What is built in is on, so it isn't among those that are off; it is found by any of its sites.</summary>
    private bool BuiltInWanted(string words) =>
        _tab != PluginTab.Off && PluginCatalog.BuiltIns is { Count: > 0 } builtIns
        && (words.Length == 0 || builtIns.Any(plugin =>
            $"{PluginCatalog.BuiltIn} {plugin.Name} {plugin.Enabled.Help} {string.Join(' ', plugin.About.Reads)}".Contains(words, StringComparison.OrdinalIgnoreCase)));

    /// <summary>All that is built in, as one tile with no switch: there is nothing to decide about it.</summary>
    private Grid BuiltInTile()
    {
        var builtIns = PluginCatalog.BuiltIns;
        var off = builtIns.Count(plugin => !plugin.IsOn(_app.Settings));
        var opens = OpensPage(PluginCatalog.BuiltInGlyph, PluginCatalog.BuiltIn, off > 0 ? $"{off} of {builtIns.Count} turned off" : $"Always on: {string.Join(", ", builtIns.Select(plugin => plugin.Name))}",
            off > 0 ? ThemeBrushes.Caution : ThemeBrushes.Secondary, on: true);
        // with no switch there, a mark that it opens
        opens.Padding = new Thickness(15, 11, 56, 11);
        var mark = new FontIcon { Glyph = "\uE76C", FontSize = 12, Margin = new Thickness(0, 0, 24, 0), HorizontalAlignment = HorizontalAlignment.Right, IsHitTestVisible = false, Foreground = ThemeBrushes.Get(ThemeBrushes.Tertiary, ActualTheme) };
        return new Grid { Children = { opens, mark } };
    }

    /// <summary>A line in the list that is no plugin.</summary>
    private TextBlock Note(string text) => new()
    {
        Text = text,
        TextWrapping = TextWrapping.Wrap,
        Margin = new Thickness(24, 16, 24, 0),
        Foreground = ThemeBrushes.Get(ThemeBrushes.Secondary, ActualTheme),
    };

    /// <summary>A plugin: what it does or what it needs, and its switch, which works without opening anything. Its icon is in the accent when it is on.</summary>
    private Grid Tile(PluginCard card)
    {
        var on = PluginCatalog.IsOn(card, _app.Settings);
        var locked = _app.Settings[EnabledKey(card)].Source == SettingSource.Environment;
        var (status, tone) = Status(card, on, locked);
        var opens = OpensPage(card.Glyph, card.Name, status ?? card.What, tone, on);
        // room for the switch, which lies over it
        opens.Padding = new Thickness(15, 11, 72, 11);
        var toggle = new LabeledSwitch { IsOn = on, IsEnabled = !locked, AccessibleName = card.Name, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 0, 16, 0) };
        toggle.Toggled += async (_, _) =>
        {
            if (_building)
                return;
            await ToggleAsync(card, toggle.IsOn);
            Build(); // the switches as the plugins are, also when the dialog was cancelled
        };
        _switches[card.Name] = toggle;
        return new Grid { Children = { opens, toggle } };
    }

    /// <summary>A tile's card, which opens the plugin's page.</summary>
    private Button OpensPage(string glyph, string name, string says, string tone, bool on)
    {
        var tile = new IconTile { Glyph = glyph };
        tile.ShowOn(on, ActualTheme);
        var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        words.Children.Add(new TextBlock { Text = name, Style = (Style)Application.Current.Resources["CardTitleStyle"], TextTrimming = TextTrimming.CharacterEllipsis, TextWrapping = TextWrapping.NoWrap });
        words.Children.Add(new TextBlock
        {
            Text = says,
            Style = (Style)Application.Current.Resources["CaptionMutedStyle"],
            Foreground = ThemeBrushes.Get(tone, ActualTheme),
            TextTrimming = TextTrimming.CharacterEllipsis,
            TextWrapping = TextWrapping.NoWrap,
        });
        var button = new Button { Content = SettingRows.Beside(tile, words), Style = (Style)Application.Current.Resources["CardButtonStyle"], Padding = new Thickness(15, 11, 15, 11), MinHeight = 72, VerticalAlignment = VerticalAlignment.Stretch };
        ToolTipService.SetToolTip(button, says);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, $"{name}, {says}");
        button.Click += (_, _) => Open(name);
        _tiles[name] = button;
        return button;
    }

    private Task ToggleAsync(PluginCard card, bool on) => card.Name switch
    {
        PluginCatalog.ServerSupport => ToggleServerAsync(on),
        _ => PluginSwitch.ToggleAsync(XamlRoot, _app, card.Plugin!, card.What, on),
    };

    private async Task ToggleServerAsync(bool on)
    {
        if (await ServerSwitch.ToggleAsync(XamlRoot, _app, on) && on)
            Open(PluginCatalog.ServerSupport); // what it needs next, a server, is there
    }

    private static SettingKey EnabledKey(PluginCard card) => card.Name switch
    {
        PluginCatalog.ServerSupport => ServerKeys.Enabled,
        _ => card.Plugin!.Enabled,
    };

    /// <summary>How a plugin stands, where its switch doesn't say it all.</summary>
    private (string? Words, string Tone) Status(PluginCard card, bool on, bool locked)
    {
        if (locked)
            return ($"Set by {EnabledKey(card).Name}", ThemeBrushes.Secondary);
        if (!on)
            return (null, ThemeBrushes.Secondary);
        if (card.Plugin is { } installed && _app.Installed.Find(installed) is { } package)
            return OnServer(package);
        if (card.Name == PluginCatalog.ServerSupport)
            return ServerProfile.From(_app.Settings) is { IsSet: true } profile ? (profile.Display, ThemeBrushes.Secondary) : ("Needs a server", ThemeBrushes.Caution);
        return card.Plugin is { Secrets.Count: > 0 } plugin && !plugin.Secrets.Any(secret => _app.Secrets.Has(secret.Name))
            ? ($"Needs its {plugin.Secrets[0].Title}", ThemeBrushes.Caution)
            : (null, ThemeBrushes.Secondary);
    }

    /// <summary>How an installed plugin that is on stands: it runs on the server, so that is where to look.</summary>
    private (string Words, string Tone) OnServer(InstalledPlugin package)
    {
        if (_app.PluginUpdates.For(package) is { } update)
            return ($"Update available: {update.Version}", ThemeBrushes.Primary);
        if (_app.Settings.Mode != DownloadMode.Server)
            return ("Needs your server", ThemeBrushes.Caution);
        var id = package.Stored.Manifest.Id;
        return _app.Queue.ServerPlugins.FirstOrDefault(plugin => plugin.Id == id) switch
        {
            null => ("Goes to your server when it connects", ThemeBrushes.Secondary),
            { Problem: not null } => ("Not running on your server", ThemeBrushes.Caution),
            _ => ("On your server", ThemeBrushes.Secondary),
        };
    }

    private async void OnAddFromFile(object sender, RoutedEventArgs e) => Added(await PluginInstall.FromFileAsync(XamlRoot, _app));

    private async void OnAddFromLink(object sender, RoutedEventArgs e) => Added(await PluginInstall.FromLinkAsync(XamlRoot, _app));

    /// <summary>A plugin just installed is opened, so what it needs next is in view.</summary>
    private void Added(string? name)
    {
        if (name is not null)
            Open(name);
    }

    /// <summary>A plugin's page, in the list's place; the list stays once it is gone, as a plugin that was removed is.</summary>
    private void Open(string name)
    {
        var drill = new DrillInNavigationTransitionInfo();
        if (name == PluginCatalog.BuiltIn || PluginCatalog.BuiltIns.Any(plugin => plugin.Name == name)) // they have one page between them
            Frame.Navigate(typeof(BuiltInPage), null, drill);
        else if (name == PluginCatalog.ServerSupport)
            Frame.Navigate(typeof(ServerPluginPage), null, drill);
        else if (PluginCatalog.Find(name) is { Plugin: { } plugin })
            Frame.Navigate(typeof(PluginOptionsPage), plugin, drill);
    }

    private void OnTab(object sender, RoutedEventArgs e)
    {
        _tab = ReferenceEquals(sender, OnlyOnTab) ? PluginTab.On : ReferenceEquals(sender, OnlyOffTab) ? PluginTab.Off : PluginTab.All;
        Build();
    }

    private void OnFindChanged(object sender, TextChangedEventArgs e) => Build();

    private void OnSizeChanged(object sender, SizeChangedEventArgs e) => PageLayout.Padding = PageEdges.For(e.NewSize.Width);

    private enum PluginTab
    {
        All,
        On,
        Off,
    }
}
