using System.Globalization;
using Ferry.App.Services;
using Ferry.Core;
using Ferry.Core.Updates;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.System;

namespace Ferry.App.Pages;

/// <summary>Version, updates, source, license and notices. Reached from Settings; a decoy has no Settings, and this as a place of its own.</summary>
public sealed partial class AboutPage : Page
{
    private readonly Updater _updater = App.Services.Updater;

    public AboutPage()
    {
        InitializeComponent();
        VersionText.Text = $"Version {Product.Describe(Product.Build)}, on .NET {Environment.Version.ToString(2)} and the Windows App SDK";
        BackToSettings.Visibility = App.Services.IsDecoy ? Visibility.Collapsed : Visibility.Visible;
        Loaded += (_, _) =>
        {
            _updater.Changed += ShowUpdate;
            ShowUpdate();
            BackToSettings.Focus(FocusState.Programmatic); // or it goes to the first thing that can take it, the box at the top
        };
        Unloaded += (_, _) => _updater.Changed -= ShowUpdate;
    }

    private void OnBackToSettings(object sender, RoutedEventArgs e) => App.Window?.ShowSettings();

    private async void OnLink(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string link })
            await Launcher.LaunchUriAsync(new Uri(link));
    }

    private void ShowUpdate()
    {
        var state = _updater.State;
        Filled.Share = state == UpdateState.Downloading ? _updater.Progress : 1;
        var checkedAt = _updater.CheckedAt is { } at
            ? $"Checked {at.ToLocalTime().ToString("g", CultureInfo.CurrentCulture)}"
            : "Not checked yet";
        (UpdateTitle.Text, UpdateDetail.Text) = state switch
        {
            UpdateState.Checking => ("Checking for updates…", Releases.ReleasesPage.Host + Releases.ReleasesPage.AbsolutePath),
            UpdateState.UpToDate => ("You have the latest version", checkedAt),
            UpdateState.NoRelease => ("No release is published yet", checkedAt),
            UpdateState.Available => ($"Ferry {_updater.Available?.Version.ToString(3)} is out", _updater.Message),
            UpdateState.Downloading => ($"Downloading Ferry {_updater.Available?.Version.ToString(3)}…", "Checked against SHA256SUMS.txt before it runs"),
            UpdateState.Failed => ("Couldn't check for updates", _updater.Message),
            _ => ("Updates", $"{checkedAt}. Ferry checks GitHub once a day when Settings allow."),
        };

        UpdateButtons.Children.Clear();
        if (state == UpdateState.Available)
        {
            var quiet = (Style)Application.Current.Resources["PillButtonStyle"];
            var skip = new Button { Content = "Skip this version", Style = quiet };
            skip.Click += (_, _) => _updater.Skip();
            var notes = new Button { Content = "What's new", Style = quiet };
            notes.Click += async (_, _) => await Launcher.LaunchUriAsync(_updater.Available!.Page);
            var install = new Button
            {
                Content = Updater.IsInstalled ? "Install and restart" : "Get it",
                Style = (Style)Application.Current.Resources["InkPillStyle"],
            };
            ButtonIcon.SetGlyph(install, "\uE896");
            install.Click += async (_, _) => await InstallAsync();
            UpdateButtons.Children.Add(skip);
            UpdateButtons.Children.Add(notes);
            UpdateButtons.Children.Add(install);
        }
        else if (state != UpdateState.Downloading)
        {
            var check = new Button { Content = "Check for updates", IsEnabled = state != UpdateState.Checking, Style = (Style)Application.Current.Resources["InkPillStyle"] };
            ButtonIcon.SetGlyph(check, Glyphs.Retry);
            check.Click += async (_, _) => await _updater.CheckAsync(manual: true);
            UpdateButtons.Children.Add(check);
        }
    }

    private async Task InstallAsync()
    {
        if (!Updater.IsInstalled)
        {
            await Launcher.LaunchUriAsync(_updater.Available?.Page ?? Releases.ReleasesPage); // a portable copy is replaced by hand
            return;
        }
        var running = App.Services.Queue.ActiveHere;
        if (running > 0 && !await Dialogs.ConfirmAsync(XamlRoot, $"{running} download{(running == 1 ? " is" : "s are")} running",
                "Ferry pauses them (what was downloaded is kept), installs the update and starts again.",
                "Pause and update", "Not now", tone: DialogTone.Caution))
            return;
        if (await _updater.DownloadAsync() is { } setup && App.Window is { } window)
            await window.InstallUpdateAsync(setup);
    }

    private void OnNotices(object sender, RoutedEventArgs e)
    {
        var show = Notices.Visibility == Visibility.Collapsed;
        Notices.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        NoticesButton.Content = show ? "Hide" : "Show";
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(NoticesButton, $"{NoticesButton.Content} the third-party notices");
    }

    private void OnSizeChanged(object sender, SizeChangedEventArgs e)
    {
        var narrow = e.NewSize.Width < PageEdges.NarrowWidth;
        PageLayout.Padding = PageEdges.For(e.NewSize.Width);
        Words.Padding = narrow ? new Thickness(23, 19, 15, 15) : new Thickness(35, 31, 23, 23);
        (Wordmark.FontSize, Wordmark.LineHeight) = narrow ? (72, 72) : (112, 104);
    }
}
