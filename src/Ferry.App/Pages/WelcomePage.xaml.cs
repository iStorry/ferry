using Ferry.App.Services;
using Ferry.Core.Settings;
using Ferry.Plugins.Server;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Storage.Pickers;

namespace Ferry.App.Pages;

/// <summary>The first run: this PC or a server, where files go, and which plugins to add.</summary>
public sealed partial class WelcomePage : Page
{
    // narrower than this, there is no room for the card beside the page
    private const double BrandWidth = 860;

    // how many steps there are before the server's own
    private const int StepsHere = 2;

    // as wide as this, its headline is at its largest
    private const double WideWidth = 1160;

    private const double HighestWater = 0.9;

    private readonly AppServices _app = App.Services;
    private ServerSetupPage? _setup;
    private bool _toServer;

    public WelcomePage()
    {
        InitializeComponent();
        Show(ChoosePanel);
        SizeChanged += (_, e) =>
        {
            var alone = e.NewSize.Width < BrandWidth;
            Brand.Visibility = alone ? Visibility.Collapsed : Visibility.Visible;
            BrandColumn.Width = new GridLength(alone ? 0 : 1, GridUnitType.Star);
            Halves.ColumnSpacing = alone ? 0 : 40;
            Halves.Padding = new Thickness(alone ? 0 : 24, 12, 0, 24);
            Choose.Padding = alone ? PageEdges.For(e.NewSize.Width) : new Thickness(0, 12, 40, 12);
            SetupFrame.Margin = new Thickness(alone ? PageEdges.For(e.NewSize.Width).Left : 0, 0, 0, 0);
            (Headline.FontSize, Headline.LineHeight) = e.NewSize.Width < WideWidth ? (52, 54) : (72, 72);
        };
    }

    private void Show(FrameworkElement panel)
    {
        ChoosePanel.Visibility = panel == ChoosePanel ? Visibility.Visible : Visibility.Collapsed;
        PlanPanel.Visibility = panel == PlanPanel ? Visibility.Visible : Visibility.Collapsed;
        Rise(panel == PlanPanel ? 0.5 : 0.25);
    }

    /// <summary>The water beside the page, as high as the steps have come.</summary>
    private void Rise(double share)
    {
        // never quite to the top, where the words are
        var level = share * HighestWater;
        Water.Height = new GridLength(level, GridUnitType.Star);
        Above.Height = new GridLength(1 - level, GridUnitType.Star);
    }

    private void OnChooseNext(object sender, RoutedEventArgs e) => ShowPlan(toServer: ServerChoice.IsChecked == true);

    /// <summary>A server is Server Support's, so that is what is asked about: the switch shows it, and the button says it is added.</summary>
    private void ShowPlan(bool toServer)
    {
        _toServer = toServer;
        ShowFolder();
        PlanTitle.Text = toServer ? "Downloads go to your server" : "Downloads go to this PC";
        PlanLead.Text = toServer
            ? "That needs the Server Support plugin. Continue to add it and set up your server."
            : "Ferry downloads links on this PC by itself. Plugins are optional.";
        PlanNext.Content = toServer ? "Add and continue" : "Start";
        ServerAdd.IsOn = toServer;
        ServerAdd.IsEnabled = !toServer;
        ServerWhat.Text = toServer
            ? "Added when your server is set up. Needed for downloading on it."
            : "Download on your own Linux server, even while this PC is off.";
        Show(PlanPanel);
    }

    /// <summary>What is added is filled.</summary>
    private void OnPluginChosen(object sender, RoutedEventArgs e) => ServerAdded.Share = ServerAdd.IsOn ? 1 : 0;

    private void OnBackToChoose(object sender, RoutedEventArgs e)
    {
        _toServer = false;
        Show(ChoosePanel);
    }

    private async void OnPlanNext(object sender, RoutedEventArgs e)
    {
        if (_toServer)
            OpenSetup();
        else if (await KeepPluginsAsync())
            App.Window?.FinishWelcome();
    }

    /// <summary>What was chosen here, kept only now: until the end of the first run, going back leaves things as they were.</summary>
    private async Task<bool> KeepPluginsAsync()
    {
        try
        {
            if (ServerAdd.IsOn && !_toServer) // the setup turns on Server Support itself, once it has worked
                _app.Change(store => store.Set(ServerKeys.Enabled.Name, "true"));
            return true;
        }
        catch (SettingsException ex)
        {
            await Dialogs.ShowErrorAsync(XamlRoot, "The plugins weren't added", ex.Message);
            return false;
        }
    }

    /// <summary>The server's setup, as the next steps of this one.</summary>
    private void OpenSetup()
    {
        if (_setup is null)
        {
            SetupFrame.Navigate(typeof(ServerSetupPage));
            _setup = (ServerSetupPage)SetupFrame.Content;
            _setup.Attach(new FirstRunSetup(StepsHere, OnSetupBack, OnSetupDone, () => App.Window?.FinishWelcome(), Rise));
        }
        else
        {
            _setup.Restart();
        }
        (ChoosePage.Visibility, SetupFrame.Visibility) = (Visibility.Collapsed, Visibility.Visible);
    }

    private void OnSetupBack()
    {
        (ChoosePage.Visibility, SetupFrame.Visibility) = (Visibility.Visible, Visibility.Collapsed);
        Show(PlanPanel);
        PlanNext.Focus(FocusState.Programmatic);
    }

    /// <summary>The server is ready, with the plugins chosen on it and saved: the first run won't be asked again.</summary>
    private void OnSetupDone()
    {
        try
        {
            _app.FinishWelcome();
        }
        catch (SettingsException e)
        {
            CrashLog.Write("saving that the welcome is done", e); // shown again next time; nothing else is lost
        }
    }

    private async void OnChangeFolder(object sender, RoutedEventArgs e)
    {
        var picker = new FolderPicker { SuggestedStartLocation = PickerLocationId.Downloads };
        picker.FileTypeFilter.Add("*");
        WinRT.Interop.InitializeWithWindow.Initialize(picker, App.Window!.Handle);
        if (await picker.PickSingleFolderAsync() is not { } folder)
            return;
        try
        {
            _app.Change(store => store.Set(SettingKey.DownloadDir.Name, folder.Path));
            ShowFolder();
        }
        catch (SettingsException ex)
        {
            await Dialogs.ShowErrorAsync(XamlRoot, "The folder wasn't changed", ex.Message);
        }
    }

    /// <summary>A long path is cut short in its box, and is whole in the tooltip.</summary>
    private void ShowFolder()
    {
        LocalFolder.Text = _app.Settings.DownloadFolder;
        ToolTipService.SetToolTip(LocalFolder, LocalFolder.Text);
    }
}
