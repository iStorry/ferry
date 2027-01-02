using Ferry.App.Services;
using Ferry.Core.Browse;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Navigation;

namespace Ferry.App.Pages;

/// <summary>
/// The Search page: the page of the tab that shows (docs/mocks/browser-tabs.html), made when the tab is first looked at and kept
/// with it, so each tab comes back as it was left.
/// </summary>
public sealed partial class BrowserPlace : Page
{
    private readonly BrowserTabs _tabs = App.Services.Tabs;
    private BrowserTab? _coming; // its page takes the place of the tab before once that has gone from the screen
    private int _frames;

    public BrowserPlace() => InitializeComponent();

    /// <summary>The page of the tab that shows, or is about to.</summary>
    public BrowserPage? Showing => _coming is { } tab ? PageOf(tab) : Content as BrowserPage;

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        _tabs.Sessions.Changed += ShowTab;
        ShowTab();
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        base.OnNavigatedFrom(e);
        _tabs.Sessions.Changed -= ShowTab;
        BringIn(); // what was coming is there on coming back
    }

    private void ShowTab()
    {
        var tab = _tabs.Sessions.Showing;
        if (_coming == tab || (_coming is null && Content is BrowserPage { Tab: var shown } && shown == tab && tab.View is not null))
            return;
        if (_coming is null && Content is null)
        {
            Content = PageOf(tab);
            return;
        }
        // making a page, and laying out one with many files, takes a while, and the tab before would stay on screen for it: that goes first
        Content = null;
        if (_coming is null)
        {
            _frames = 0;
            CompositionTarget.Rendering += OnFrame;
        }
        _coming = tab;
    }

    private static BrowserPage PageOf(BrowserTab tab)
    {
        if (tab.View is not BrowserPage page)
            tab.View = page = new BrowserPage(tab);
        return page;
    }

    private void OnFrame(object? sender, object e)
    {
        if (++_frames > 1) // the first is the one without the tab before
            BringIn();
    }

    private void BringIn()
    {
        if (_coming is not { } tab)
            return;
        CompositionTarget.Rendering -= OnFrame;
        _coming = null;
        var page = PageOf(tab);
        Content = page;
        // what had the focus went with the tab before: the keys go to this one, once it is laid out
        DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () => page.Focus(FocusState.Programmatic));
    }
}
