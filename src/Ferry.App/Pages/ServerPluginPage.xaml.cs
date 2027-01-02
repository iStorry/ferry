using Ferry.App.Services;
using Ferry.Core.Files;
using Ferry.Core.Settings;
using Ferry.Core.Text;
using Ferry.Core;
using Ferry.Plugins.Server;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using Microsoft.UI.Xaml;
using Windows.Storage.Pickers;

namespace Ferry.App.Pages;

/// <summary>Server Support's own page: on or off, this PC or the server, and the server's settings.</summary>
public sealed partial class ServerPluginPage : Page
{
    private const string ModeNotSaved = "The choice wasn't saved";

    private readonly AppServices _app = App.Services;
    private readonly SettingRows _rows;
    private Border? _statusCard;
    private Border? _keyCard;
    private string? _tested; // the last "Test connection" answer, shown once on the card
    private Task<(SshTools? Tools, string? Problem)>? _ssh;
    private string? _sshPath;

    public ServerPluginPage()
    {
        InitializeComponent();
        _rows = new SettingRows(_app, Header.ShowProblem, Build);
        Loaded += (_, _) =>
        {
            _app.Queue.StatusChanged += OnStatusChanged;
            Build();
        };
        Unloaded += (_, _) => _app.Queue.StatusChanged -= OnStatusChanged;
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        Header.OpenedIn(this, Back);
    }

    private FerrySettings Settings => _app.Settings;

    private void Build()
    {
        _rows.Building = true;
        Header.Toggle.IsOn = Settings.ServerSupportIsOn;
        Header.ShowOn(Header.Toggle.IsOn);
        Header.Toggle.IsEnabled = Settings[ServerKeys.Enabled].Source != SettingSource.Environment;
        var set = ServerProfile.From(Settings).IsSet;
        ShowFacts(set);
        WhereGroup.Visibility = AdvancedGroup.Visibility = set ? Visibility.Visible : Visibility.Collapsed;
        ShowMode();
        BuildServer();
        AdvancedRows.Children.Clear();
        foreach (var key in ServerKeys.Advanced)
            AdvancedRows.Children.Add(_rows.AdvancedRow(key));
        _rows.Building = false;
    }

    /// <summary>Under the page's name: how the plugin and the server are.</summary>
    private void ShowFacts(bool set)
    {
        Header.What = PluginCatalog.Find(PluginCatalog.ServerSupport)?.What ?? "";
        Header.Glyph = Glyphs.Server;
        if (!Settings.ServerSupportIsOn)
            Header.ShowFacts();
        else if (!set)
            Header.ShowFacts(Pill.Make("Not set up", ActualTheme));
        else if (_app.Queue.Status is ModeStatus.Connected or ModeStatus.Offline)
            Header.ShowFacts(Pill.For(_app.Queue.Status, ActualTheme));
        else
            Header.ShowFacts();
    }

    /// <summary>This PC or the server, in words, and the switch set to it.</summary>
    private void ShowMode()
    {
        var server = Settings.Mode == DownloadMode.Server;
        var locked = Settings[ServerKeys.Mode].Source == SettingSource.Environment;
        var folder = Folders.Shorten(Settings.DownloadFolder);
        var (title, detail) = server
            ? ($"On {ServerProfile.From(Settings).Display}, then here",
               $"Your server downloads, even while this PC is off; finished files come to {folder} over SSH, checked with SHA-256.")
            : ("On this PC", $"Files download straight into {folder}.");
        if (locked)
            detail += $" Set by {ServerKeys.Mode.Name} in the environment, so it can't be changed here.";
        WhereRow.Children.Clear();
        WhereRow.Children.Add(SettingRows.Card(server ? Glyphs.Server : Glyphs.Pc, title, detail, SettingRows.ModeChoice(server, locked, OnModeChosen)));
    }

    private void OnModeChosen(bool server)
    {
        if (_rows.Building || server == (Settings.Mode == DownloadMode.Server))
            return;
        _ = Dialogs.GuardAsync(XamlRoot, ModeNotSaved, () => ChooseModeAsync(server));
    }

    private async Task ChooseModeAsync(bool server)
    {
        if (await ServerSwitch.SetModeAsync(XamlRoot, _app, server) is { } problem)
            Header.ShowProblem(ModeNotSaved, problem);
        Build(); // the choice as it is, also when the dialog was cancelled
    }

    /// <summary>Only the status card changes, so a value being typed or a list opened elsewhere is left alone.</summary>
    private void OnStatusChanged()
    {
        var at = _statusCard is null ? -1 : ServerSection.Children.IndexOf(_statusCard);
        if (at < 0 || ServerProfile.From(Settings) is not { IsSet: true } profile)
        {
            Build();
            return;
        }
        _statusCard = StatusCard(profile);
        ServerSection.Children[at] = _statusCard;
        ShowFacts(set: true);
    }

    private void BuildServer()
    {
        ServerSection.Children.Clear();
        (_statusCard, _keyCard) = (null, null);
        var profile = ServerProfile.From(Settings);
        if (!profile.IsSet)
        {
            var setup = new Button { Content = "Set up a server…", Style = (Style)Application.Current.Resources["InkPillStyle"] };
            setup.Click += (_, _) => App.Window?.ShowServerSetup();
            ServerSection.Children.Add(SettingRows.Card(Glyphs.Server, "No server set up",
                "Needs a Linux server you can log in to with SSH. Ferry puts a small agent on it.", setup));
            return;
        }

        _statusCard = StatusCard(profile);
        ServerSection.Children.Add(_statusCard);
        ServerSection.Children.Add(SshCard());

        var keep = _rows.Control(ServerKeys.ServerKeepFiles);
        if (keep is LabeledSwitch keepSwitch)
            keepSwitch.Caption = "Keep them";
        ServerSection.Children.Add(SettingRows.Card("\uE8B7", "Files on the server", "Removed once they're here and the SHA-256 matches", keep));
        ServerSection.Children.Add(SealCard());
        _keyCard = KeyCard();
        ServerSection.Children.Add(_keyCard);
        ServerSection.Children.Add(SettingRows.Card("\uEC4A", "Speed limit for bringing files here", "The server's own downloads follow the limit in Settings.", _rows.Control(ServerKeys.TransferLimit)));

        var forget = new Button { Content = "Forget…", Style = (Style)Application.Current.Resources["SoftRowPillStyle"], Foreground = ThemeBrushes.Get(ThemeBrushes.Critical, ActualTheme) };
        forget.Click += async (_, _) =>
        {
            forget.IsEnabled = false; // removing the agent connects first: one click is enough
            try
            {
                await ForgetAsync(profile);
            }
            finally
            {
                forget.IsEnabled = true;
            }
        };
        ServerSection.Children.Add(SettingRows.Card("\uE74D", "Forget this server",
            "Removes the login from this PC and goes back to downloading here; optionally removes the agent from the server too.", forget));
    }

    /// <summary>Whether finished files wait on the server encrypted, for this PC alone.</summary>
    private Border SealCard()
    {
        var toggle = new LabeledSwitch
        {
            IsOn = ServerSeal.IsOn(Settings),
            AccessibleName = ServerKeys.ServerSealKey.Title,
            IsEnabled = Settings[ServerKeys.ServerSealKey].Source != SettingSource.Environment,
        };
        toggle.Toggled += (_, _) =>
        {
            if (_rows.Building)
                return;
            try
            {
                _app.Change(store => toggle.IsOn ? ServerSeal.TurnOn(store, _app.Secrets) : ServerSeal.TurnOff(store));
                ShowKeyCard(); // there is a key to back up the first time it is turned on
            }
            catch (Exception e) when (e is SettingsException or IOException or UnauthorizedAccessException)
            {
                Header.ShowProblem("Encryption wasn't changed", e.Message);
                Build(); // the switch as it is
            }
        };
        return SettingRows.Card("\uE72E", "Encrypt finished files on the server",
            "Only this PC can open them, so the server's disk shows their names but not what is in them. A file isn't encrypted while it downloads, and needs its size once more " +
            "in free space at the end. The server never gets the key that opens them.", toggle);
    }

    /// <summary>The key that opens those files: in a backup or not, and the buttons to save it to one or restore it from one.</summary>
    private Border KeyCard()
    {
        var hasKey = ServerSeal.HasKey(_app.Secrets);
        var save = new Button { Content = "Save…", Style = (Style)Application.Current.Resources["SoftRowPillStyle"], IsEnabled = hasKey };
        AutomationProperties.SetName(save, "Save a backup of the key");
        save.Click += async (_, _) => await Dialogs.GuardAsync(XamlRoot, "The key wasn't saved", SaveKeyAsync);
        var restore = new Button { Content = "Restore…", Style = (Style)Application.Current.Resources["SoftRowPillStyle"] };
        AutomationProperties.SetName(restore, "Restore the key from a backup");
        restore.Click += async (_, _) => await Dialogs.GuardAsync(XamlRoot, "The key wasn't restored", RestoreKeyAsync);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        buttons.Children.Add(save);
        buttons.Children.Add(restore);
        var words = !hasKey ? "There is no key yet: it is made when you turn encryption on. If another Ferry has encrypted files, restore its key here to open them."
            : ServerSeal.IsBackedUp(Settings, _app.Secrets) ? "Backed up. Keep that file somewhere other than this PC, and remember its password: nobody can open it without."
            : "Not backed up. If this PC or your Windows account is lost, the encrypted files still on the server can't be opened.";
        return SettingRows.Card("\uE8D7", "Key backup", words, buttons);
    }

    private void ShowKeyCard()
    {
        var at = _keyCard is null ? -1 : ServerSection.Children.IndexOf(_keyCard);
        if (at < 0)
            return;
        _keyCard = KeyCard();
        ServerSection.Children[at] = _keyCard;
    }

    private async Task SaveKeyAsync()
    {
        var password = "";
        // the password first: the picker makes the file, which would be left there empty
        if (!await Dialogs.AskPasswordsAsync(XamlRoot, "Save a backup of the key",
                $"The file opens only with this password, of at least {KeyBackup.ShortestPassword} characters. Whoever has both can open your encrypted files, and if you forget it, the backup is of no use.",
                ["Password", "The same password again"], "Choose where…", entered =>
                {
                    password = entered[0];
                    return Task.FromResult(password.Length < KeyBackup.ShortestPassword ? $"It needs at least {KeyBackup.ShortestPassword} characters."
                        : password != entered[1] ? "The two aren't the same." : null);
                }))
            return;
        var picker = new FileSavePicker { SuggestedStartLocation = PickerLocationId.DocumentsLibrary, SuggestedFileName = "Ferry server key" };
        picker.FileTypeChoices.Add("Ferry key backup", [KeyBackup.Suffix]);
        WinRT.Interop.InitializeWithWindow.Initialize(picker, App.Window!.Handle);
        if (await picker.PickSaveFileAsync() is not { } file)
            return;
        var saved = await Task.Run(() => ServerSeal.Backup(_app.Secrets, file.Path, password));
        _app.Change(store => ServerSeal.SetBackedUp(store, saved));
        ShowKeyCard();
    }

    private async Task RestoreKeyAsync()
    {
        var picker = new FileOpenPicker { SuggestedStartLocation = PickerLocationId.DocumentsLibrary };
        picker.FileTypeFilter.Add(KeyBackup.Suffix);
        WinRT.Interop.InitializeWithWindow.Initialize(picker, App.Window!.Handle);
        if (await picker.PickSingleFileAsync() is not { } file)
            return;
        byte[] keys = [];
        if (!await Dialogs.AskPasswordsAsync(XamlRoot, "Restore the key", $"The password {file.Name} was saved with. A key this PC already has is kept too.", ["Password"], "Restore", async entered =>
            {
                try
                {
                    keys = await Task.Run(() => ServerSeal.ReadBackup(file.Path, entered[0]));
                    return null;
                }
                catch (Exception e) when (e is InvalidDataException or IOException or UnauthorizedAccessException)
                {
                    return e.Message;
                }
            }))
            return;
        var isNew = false;
        _app.Change(store =>
        {
            (var settings, isNew) = ServerSeal.Restore(store, _app.Secrets, keys);
            return settings;
        });
        ShowKeyCard();
        await Dialogs.TellAsync(XamlRoot, isNew ? "The key is restored" : "This PC already has that key",
            isNew ? "Files encrypted for it open here now. Any that failed in Downloads can be tried again." : "Nothing was changed.");
    }

    /// <summary>The server, its state, and the buttons to test it or set it up again.</summary>
    private Border StatusCard(ServerProfile profile)
    {
        var status = _app.Queue.Status;
        var title = new StackPanel { Spacing = 4 };
        title.Children.Add(new TextBlock { Text = profile.Display, Style = (Style)Application.Current.Resources["CardTitleStyle"] });
        var state = Pill.For(status, ActualTheme);
        state.HorizontalAlignment = HorizontalAlignment.Left;
        title.Children.Add(state);
        var tested = _tested is null ? "" : $" · Test: {_tested}";
        _tested = null;
        var detail = tested.Length > 0 && status != ModeStatus.Connected ? $"{_app.Queue.StatusDetail}{tested}" : status == ModeStatus.Connected
            ? $"{(_app.Queue.ServerFreeBytes is { } free ? $"{Units.Size(free)} free · " : "")}host key {Short(profile.HostKey)}{tested}"
            : status is ModeStatus.Offline or ModeStatus.Connecting or ModeStatus.Reconnecting or ModeStatus.Disconnecting
                ? _app.Queue.StatusDetail
                : $"Host key {Short(profile.HostKey)}";
        var test = new Button { Content = "Test connection", IsEnabled = Settings.Mode == DownloadMode.Server, Style = (Style)Application.Current.Resources["SoftRowPillStyle"] };
        test.Click += async (_, _) =>
        {
            test.IsEnabled = false;
            test.Content = "Testing…";
            await _app.Queue.RetryNowAsync();
            _tested = _app.Queue.Status == ModeStatus.Connected
                ? $"answered at {DateTime.Now:t}"
                : _app.Queue.Status is ModeStatus.Connecting or ModeStatus.Reconnecting ? "reconnecting" : "didn't answer";
            OnStatusChanged(); // the card again, with the answer
        };
        var again = new Button { Content = "Set up again…", Style = (Style)Application.Current.Resources["SoftRowPillStyle"] };
        again.Click += (_, _) => App.Window?.ShowServerSetup();
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        buttons.Children.Add(test);
        buttons.Children.Add(again);
        return SettingRows.Card(Glyphs.Server, title, detail, buttons);
    }

    private static string Short(string? fingerprint) =>
        fingerprint is { Length: > 18 } whole ? $"{whole[..14]}…{whole[^4..]}" : fingerprint ?? "";

    /// <summary>The OpenSSH client server mode runs (or why there is none, and the fix), and the key it logs in with.</summary>
    private Border SshCard()
    {
        var title = new StackPanel();
        title.Children.Add(new TextBlock { Text = "OpenSSH client", Style = (Style)Application.Current.Resources["CardTitleStyle"] });
        var state = new TextBlock
        {
            Text = "Checking…",
            TextWrapping = TextWrapping.Wrap,
            IsTextSelectionEnabled = true,
            Foreground = ThemeBrushes.Get(ThemeBrushes.Tertiary, ActualTheme),
            Style = (Style)Application.Current.Resources["CaptionMutedStyle"],
        };
        title.Children.Add(state);
        var check = new Button { Content = "Check again", Style = (Style)Application.Current.Resources["SoftRowPillStyle"] };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(check, "Check the OpenSSH client again");
        async Task ShowAsync(bool again)
        {
            check.IsEnabled = false;
            var (tools, problem) = await SshAnswer(again);
            state.Text = tools is null ? problem ?? "" : $"{tools.Display}\n{Safety()}";
            state.Foreground = ThemeBrushes.Get(tools is null ? ThemeBrushes.Critical : ThemeBrushes.Secondary, ActualTheme);
            check.IsEnabled = true;
        }
        check.Click += async (_, _) => await ShowAsync(again: true);
        _ = ShowAsync(again: false);
        var key = Settings.Text(ServerKeys.ServerKey) is { Length: > 0 } file ? $"Logs in with {file}" : "Logs in with the key set up before";
        return SettingRows.Card("\uE8D7", title, $"{key}. To use another client, set {ServerKeys.SshPath.Name} under SSH and the agent.", check);
    }

    private string Safety() => ServerConnection.SafetyOf(Settings, _app.Secrets) switch
    {
        QuantumSafety.Safe => "Quantum-safe: Ferry doesn't connect to this server any other way",
        QuantumSafety.ServerTooOld => "Not quantum-safe: the server's SSH is too old for it (OpenSSH 8.9 or newer can)",
        QuantumSafety.ClientTooOld => "Not quantum-safe: this OpenSSH client can't; the one that comes with Ferry's installer can",
        _ => "Whether it is quantum-safe shows once Ferry has connected",
    };

    /// <summary>Whether there is a client, asked once per page: again only when asked to, or for another path. It starts ssh to find out.</summary>
    private Task<(SshTools? Tools, string? Problem)> SshAnswer(bool again)
    {
        var path = Settings.Text(ServerKeys.SshPath);
        if (again || _ssh is null || _sshPath != path)
            (_ssh, _sshPath) = (Task.Run(() => SshTools.CheckAsync(path, CancellationToken.None)), path);
        return _ssh;
    }

    private async Task ForgetAsync(ServerProfile profile)
    {
        var removeAgent = new CheckBox { Content = "Also remove the agent from the server (its files and queue stay)" };
        var content = new StackPanel { Spacing = 8 };
        content.Children.Add(new TextBlock
        {
            Text = "Ferry removes the login from this PC and downloads here again. Files still on the server stay there.",
            TextWrapping = TextWrapping.Wrap,
        });
        content.Children.Add(removeAgent);
        if (!await Dialogs.ConfirmAsync(XamlRoot, $"Forget {profile.Display}?", content, "Forget", "Cancel", primaryIsDefault: false,
                                         tone: DialogTone.Danger))
            return;
        if (removeAgent.IsChecked == true)
        {
            try
            {
                await Task.Run(() => ServerSetup.RemoveAgentAsync(Settings, _app.Secrets, CancellationToken.None));
            }
            catch (Exception e) when (e is StageException or HostKeyChangedException)
            {
                await Dialogs.ShowErrorAsync(XamlRoot, "The agent was not removed", e.Message);
            }
        }
        try
        {
            ServerSetup.Forget(_app.Store, _app.Secrets);
        }
        catch (SettingsException e)
        {
            await Dialogs.ShowErrorAsync(XamlRoot, "The server wasn't forgotten", e.Message);
            return;
        }
        _app.Reload();
        Build();
    }

    private async void OnToggled(object sender, RoutedEventArgs e)
    {
        if (_rows.Building)
            return;
        var on = Header.Toggle.IsOn;
        if (await ServerSwitch.ToggleAsync(XamlRoot, _app, on) && !on)
            Header.GoBack(); // nothing here applies while it is off; the list says how to turn it on
        else
            Build(); // the switch as the plugin is, also when the dialog was cancelled
    }

    private void OnSizeChanged(object sender, SizeChangedEventArgs e) => PageEdges.Under(Back, PageLayout, e.NewSize.Width);
}
