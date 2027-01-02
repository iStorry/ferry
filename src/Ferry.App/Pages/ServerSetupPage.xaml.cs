using Ferry.App.Services;
using Ferry.Core;
using Ferry.Core.Settings;
using Ferry.Core.Text;
using Ferry.Plugins.Server;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Storage.Pickers;

namespace Ferry.App.Pages;

/// <summary>The server setup: the server's login, its key, setting up, and done.</summary>
public sealed partial class ServerSetupPage : Page
{
    private static readonly (string Title, string Says)[] Steps =
    [
        ("Your server", "Any Linux server you can log in to with SSH (x64 or arm64). Ferry logs in once with your password and swaps it for a key of its own; the password isn't saved. Nothing runs as root and no port is opened."),
        ("Is this your server?", ""), // what to say depends on the key (Trust)
        ("Setting it up", "This takes a minute; the agent is about 15 MB."),
        ("Server mode is on", "Links you add are downloaded by your server, then brought to this PC and checked. Closing Ferry doesn't stop them."),
    ];

    private readonly AppServices _app = App.Services;
    private bool _left;
    private FirstRunSetup? _firstRun;
    private TaskCompletionSource<bool>? _trust;
    private bool _settingUp;
    private CancellationTokenSource? _setupCancel;
    private (Level Level, FontIcon Icon, ProgressRing Ring)? _current;

    public ServerSetupPage()
    {
        InitializeComponent();
        // leaving while the host key is asked about is a no, and a setup still running stops: nothing waits for ever
        Unloaded += (_, _) =>
        {
            _left = true;
            _trust?.TrySetResult(false);
            _setupCancel?.Cancel();
        };
        var profile = ServerProfile.From(_app.Settings);
        HostBox.Text = profile.Host;
        UserBox.Text = profile.User;
        PortBox.Value = profile.Port;
        Show(ServerPanel, 0);
        _ = CheckSshAsync(); // the form is usable meanwhile; the bar appears if there's no client
    }

    private void Show(FrameworkElement panel, int step)
    {
        foreach (var each in new FrameworkElement[] { ServerPanel, HostKeyPanel, WorkingPanel, DonePanel })
            each.Visibility = each == panel ? Visibility.Visible : Visibility.Collapsed;
        // in the first run, its own steps came before these
        var before = _firstRun?.Before ?? 0;
        StepCount.Text = $"Step {before + step + 1} of {before + Steps.Length}";
        (StepTitle.Text, StepSays.Text) = Steps[step];
        Come.Share = (double)(before + step + 1) / (before + Steps.Length);
        _firstRun?.At(Come.Share);
        Control? main = panel == ServerPanel ? HostBox : panel == HostKeyPanel ? TrustButton : panel == DonePanel ? FinishButton : null;
        if (main is not null)
            DispatcherQueue.TryEnqueue(() => main.Focus(FocusState.Programmatic)); // once it has been laid out
    }

    /// <summary>The first run has this page instead of the plugin's page: Back and the end go to it.</summary>
    public void Attach(FirstRunSetup firstRun)
    {
        _firstRun = firstRun;
        BackToPlugin.Visibility = Visibility.Collapsed;
        Restart();
    }

    /// <summary>Back at the login, what was typed still there.</summary>
    public void Restart() => Show(ServerPanel, 0);

    private async void OnTryAgain(object sender, RoutedEventArgs e)
    {
        Show(ServerPanel, 0);
        await CheckSshAsync();
    }

    /// <summary>Whether there is an OpenSSH client to set up with; if not, the form says why and how to fix it.</summary>
    private async Task<bool> CheckSshAsync()
    {
        var (tools, problem) = await Task.Run(() => SshTools.CheckAsync(_app.Settings.Text(ServerKeys.SshPath), CancellationToken.None));
        (SshProblem.Message, SshProblem.IsOpen) = (problem ?? "", tools is null);
        return tools is not null;
    }

    private void OnBack(object sender, RoutedEventArgs e)
    {
        if (_firstRun is { } firstRun)
            firstRun.Back();
        else
            App.Window?.ShowServerPlugin();
    }

    private void OnCancelSetup(object sender, RoutedEventArgs e)
    {
        CancelSetup.IsEnabled = false;
        _trust?.TrySetResult(false);
        _setupCancel?.Cancel();
    }

    private void OnLoginChoice(object sender, RoutedEventArgs e)
    {
        var key = LoginKey.IsChecked == true;
        PasswordBox.Visibility = key ? Visibility.Collapsed : Visibility.Visible;
        KeyPanel.Visibility = key ? Visibility.Visible : Visibility.Collapsed;
    }

    private async void OnBrowseKey(object sender, RoutedEventArgs e)
    {
        var picker = new FileOpenPicker { SuggestedStartLocation = PickerLocationId.DocumentsLibrary };
        picker.FileTypeFilter.Add("*");
        WinRT.Interop.InitializeWithWindow.Initialize(picker, App.Window!.Handle);
        if (await picker.PickSingleFileAsync() is { } file)
            KeyFileBox.Text = file.Path;
    }

    private async void OnConnect(object sender, RoutedEventArgs e)
    {
        if (_settingUp)
            return; // a second click while the key file is read, or the setup runs
        _settingUp = true;
        ServerBack.IsEnabled = false; // or the setup would carry on out of sight, asking about a host key nobody can see
        try
        {
            await ConnectAsync();
        }
        finally
        {
            _settingUp = false;
            ServerBack.IsEnabled = true;
        }
    }

    private async Task ConnectAsync()
    {
        FormError.IsOpen = false;
        if (!await CheckSshAsync())
            return; // the bar above the form says what to install; Connect checks again
        var (host, user) = (HostBox.Text.Trim(), UserBox.Text.Trim());
        if (host.Length == 0 || user.Length == 0)
        {
            Fail("Give the server and the user.");
            return;
        }
        ServerSetupRequest request;
        if (LoginKey.IsChecked == true)
        {
            var keyFile = KeyFileBox.Text.Trim();
            if (keyFile.Length == 0)
            {
                Fail("Choose the private key file.");
                return;
            }
            try
            {
                // OpenSSH reads the key itself: it is used where it is, never copied
                if (await Task.Run(() => ServerSetup.KeyNeedsPassphraseAsync(_app.Settings, keyFile, CancellationToken.None)) && PassphraseBox.Password.Length == 0)
                {
                    Fail("The key has a passphrase; type it under the file.");
                    return;
                }
            }
            catch (StageException ex)
            {
                Fail(ex.Message);
                return;
            }
            request = new ServerSetupRequest(host, (int)PortBox.Value, user, KeyFile: keyFile,
                                             Passphrase: PassphraseBox.Password.Length > 0 ? PassphraseBox.Password : null);
        }
        else
        {
            if (PasswordBox.Password.Length == 0)
            {
                Fail("Type the password (it is used once and not saved).");
                return;
            }
            request = new ServerSetupRequest(host, (int)PortBox.Value, user, Password: PasswordBox.Password);
        }
        if (!_left)
            await RunSetupAsync(request);
    }

    private void Fail(string message) => (FormError.Message, FormError.IsOpen) = (message, true);

    private async Task RunSetupAsync(ServerSetupRequest request)
    {
        Tasks.Children.Clear();
        _current = null;
        SetupError.IsOpen = false;
        FailedButtons.Visibility = Visibility.Collapsed;
        Show(WorkingPanel, 2);
        using var cancel = new CancellationTokenSource();
        _setupCancel = cancel;
        (CancelSetup.Visibility, CancelSetup.IsEnabled) = (Visibility.Visible, true);
        var wasOnServer = _app.Settings.Mode == DownloadMode.Server;
        try
        {
            var done = await Task.Run(() => ServerSetup.RunAsync(request, _app.Store, _app.Secrets, Trust,
                step => DispatcherQueue.TryEnqueue(() => Step(step)), cancel.Token));
            MarkCurrent(failed: false);
            _app.Reload(); // mode is now server; the queue host connects to it
            if (wasOnServer)
                _ = _app.Queue.SwitchAsync(); // it was already, so nothing says to: the session open is for what was set up before
            _firstRun?.Done();
            ShowDone(done);
        }
        catch (OperationCanceledException)
        {
            Stopped("You cancelled it.");
        }
#pragma warning disable CA1031 // whatever it was, the page says so and offers the way back, rather than spinning for ever
        catch (Exception ex)
#pragma warning restore CA1031
        {
            if (ex is not (StageException or HostKeyChangedException or AgentVersionException or SettingsException or IOException or UnauthorizedAccessException or InvalidDataException))
                CrashLog.Write("setting up the server", ex);
            Stopped(ex.Message);
        }
        finally
        {
            _setupCancel = null;
            CancelSetup.Visibility = Visibility.Collapsed;
        }
    }

    private void Stopped(string why)
    {
        MarkCurrent(failed: true);
        (SetupError.Message, SetupError.IsOpen) = (why, true);
        FailedButtons.Visibility = Visibility.Visible;
        Show(WorkingPanel, 2);
        (StepTitle.Text, StepSays.Text) = ("Setup stopped", "Nothing was saved on this PC.");
        DispatcherQueue.TryEnqueue(() => TryAgainButton.Focus(FocusState.Programmatic)); // once it has been laid out
    }

    /// <summary>Asked on SSH's thread with the server's fingerprint: show it, and wait for the answer.</summary>
    private bool Trust(string fingerprint)
    {
        var answer = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        _trust = answer;
        DispatcherQueue.TryEnqueue(() =>
        {
            Fingerprint.Text = fingerprint;
            Show(HostKeyPanel, 1);
            StepSays.Text = HostKeyWords(fingerprint);
        });
        return answer.Task.GetAwaiter().GetResult();
    }

    /// <summary>What to say about a host key: a first meeting, or a change from the key Ferry had for this very server.</summary>
    private string HostKeyWords(string fingerprint)
    {
        var (host, user) = (HostBox.Text.Trim(), UserBox.Text.Trim());
        var known = ServerProfile.From(_app.Settings);
        if (known.Host != host || known.Port != (int)PortBox.Value || known.HostKey is not { } before)
            return $"This is the first time Ferry connects to {user}@{host}. Check that its key matches before going on; if it changes later, Ferry stops and warns you.";
        return ServerProfile.SameKey(before, fingerprint)
            ? $"This is the key Ferry already has for {host}."
            : $"This is not the key Ferry has for {host}, which was {before}. Go on only if you know why it changed, such as the server being reinstalled; otherwise someone may be intercepting the connection.";
    }

    private void OnTrust(object sender, RoutedEventArgs e)
    {
        Show(WorkingPanel, 2);
        _trust?.TrySetResult(true);
    }

    private void OnDistrust(object sender, RoutedEventArgs e)
    {
        Show(WorkingPanel, 2);
        _trust?.TrySetResult(false);
    }

    /// <summary>A new step began: the previous one is done, and its card filled.</summary>
    private void Step(string text)
    {
        MarkCurrent(failed: false);
        var row = new Grid { ColumnSpacing = 16, Padding = new Thickness(23, 15, 23, 15) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var words = new TextBlock { Text = text, Style = (Style)Application.Current.Resources["CardTitleStyle"], TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(words, 1);
        row.Children.Add(words);
        var ring = new ProgressRing { Width = 16, Height = 16, IsActive = true };
        var icon = new FontIcon { FontSize = 16, Visibility = Visibility.Collapsed };
        row.Children.Add(ring);
        row.Children.Add(icon);
        var level = new Level();
        Tasks.Children.Add(new Border { Style = (Style)Application.Current.Resources["CardStyle"], Padding = default, MinHeight = 56, Child = new Grid { Children = { level, row } } });
        _current = (level, icon, ring);
        Motion.Arrive(Tasks.Children[^1]);
    }

    private void MarkCurrent(bool failed)
    {
        if (_current is not { } current)
            return;
        current.Ring.IsActive = false;
        current.Ring.Visibility = Visibility.Collapsed;
        current.Icon.Visibility = Visibility.Visible;
        current.Icon.Glyph = failed ? "\uE711" : "\uE73E";
        current.Icon.Foreground = ThemeBrushes.Get(failed ? ThemeBrushes.Critical : ThemeBrushes.Primary, ActualTheme);
        current.Level.Share = failed ? 0 : 1;
        _current = null;
    }

    private void ShowDone(ServerSetupResult done)
    {
        Summary.Children.Clear();
        Summary.RowDefinitions.Clear();
        (string, string)[] rows =
        [
            ("Server", $"{done.Display} ({done.Rid})"),
            ("Login", done.CreatedKey ? $"Ferry's own key, readable only by you: {done.KeyFile}" : $"Your key, used where it is: {done.KeyFile}"),
            ("Host key", done.HostKey),
            ("Files on the server", _app.Settings.KeepServerFiles
                ? $"{_app.Settings.Text(ServerKeys.ServerFolder)}, kept after they're here"
                : $"{_app.Settings.Text(ServerKeys.ServerFolder)}, removed once they're here"),
            ("Files here", _app.Settings.DownloadFolder),
        ];
        for (var i = 0; i < rows.Length; i++)
        {
            Summary.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var name = new TextBlock { Text = rows[i].Item1, Foreground = ThemeBrushes.Get(ThemeBrushes.Secondary, ActualTheme) };
            // paths and keys are long: cut short here, whole in the tooltip
            var value = new TextBlock { Text = rows[i].Item2, TextWrapping = TextWrapping.NoWrap, TextTrimming = TextTrimming.CharacterEllipsis, IsTextSelectionEnabled = true };
            ToolTipService.SetToolTip(value, rows[i].Item2);
            Grid.SetRow(name, i);
            Grid.SetRow(value, i);
            Grid.SetColumn(value, 1);
            Summary.Children.Add(name);
            Summary.Children.Add(value);
        }
        Show(DonePanel, 3);
        StepSays.Text = $"{done.Display} answered{(done.FreeBytes is { } free ? $" and has {Units.Size(free)} to work with" : "")}. {Steps[3].Says}";
    }

    private void OnFinish(object sender, RoutedEventArgs e)
    {
        if (_firstRun is { } firstRun)
            firstRun.Finish();
        else
            App.Window?.ShowDownloads();
    }

    /// <summary>A number's box in WinUI keeps its own padding, so its text sits higher than the others'.</summary>
    private void OnPortLoaded(object sender, RoutedEventArgs e)
    {
        if (VisualTree.Descendant<TextBox>(PortBox) is { } box)
            box.Padding = HostBox.Padding;
    }

    private void OnSizeChanged(object sender, SizeChangedEventArgs e)
    {
        var narrow = e.NewSize.Width < PageEdges.NarrowWidth;
        Body.Padding = _firstRun is not null ? new Thickness(0, 12, PageEdges.For(e.NewSize.Width).Right, 32) : PageEdges.For(e.NewSize.Width); // the first run keeps the left edge
        Words.Padding = narrow ? new Thickness(23, 19, 23, 19) : new Thickness(35, 27, 35, 27);
        (StepTitle.FontSize, StepTitle.LineHeight) = narrow ? (36, 42) : (56, 60);
        Grid.SetColumnSpan(HostBox, narrow ? 3 : 1);
        Grid.SetRow(UserBox, narrow ? 1 : 0);
        Grid.SetRow(PortBox, narrow ? 1 : 0);
        Grid.SetColumn(UserBox, narrow ? 0 : 1);
        Grid.SetColumnSpan(UserBox, narrow ? 2 : 1);
    }
}

/// <summary>What the first run hears from the server's setup when it has that page among its own steps.</summary>
/// <param name="Before">how many steps the first run had before these</param>
/// <param name="Back">leaving, with nothing kept</param>
/// <param name="Done">the server is set up</param>
/// <param name="Finish">on to the app</param>
/// <param name="At">how far all the steps have come, from 0 to 1</param>
public sealed record FirstRunSetup(int Before, Action Back, Action Done, Action Finish, Action<double> At);
