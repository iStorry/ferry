using Ferry.App.Services;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;

namespace Ferry.App.Pages;

/// <summary>
/// The Browser: the page of the tab that shows (docs/mocks/browser-tabs.html), made when the tab is first looked at and kept
/// with it, so each tab comes back as it was left.
/// </summary>
public sealed partial class BrowserPlace : Page
{
    private readonly BrowserTabs _tabs = App.Services.Tabs;

    public BrowserPlace() => InitializeComponent();

    /// <summary>The page of the tab that shows.</summary>
    public BrowserPage? Showing => Content as BrowserPage;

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
    }

    private void ShowTab()
    {
        var tab = _tabs.Sessions.Showing;
        if (Showing?.Tab == tab && tab.View is not null)
            return;
        if (tab.View is not BrowserPage page)
            tab.View = page = new BrowserPage(tab);
        var swapped = Showing is not null;
        Content = page;
        // what had the focus went with the tab before: the keys go to this one, once it is laid out
        if (swapped)
            DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () => page.Focus(FocusState.Programmatic));
    }
}
