using Ferry.App.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Animation;

namespace Ferry.App.Pages;

/// <summary>The top of a plugin's page. The page says what it is, what is on its switch and in its facts; the way back and the card are kept here.</summary>
public sealed partial class PluginHeader : UserControl
{
    private Page? _page;

    public PluginHeader()
    {
        InitializeComponent();
        Loaded += (_, _) => BackButton.Focus(FocusState.Programmatic); // or it goes to the first thing that can take it, the box at the top
    }

    /// <summary>The plugin's name, which is also what a screen reader calls its switch.</summary>
    public string Title
    {
        get => Heading.Text;
        set
        {
            Heading.Text = value;
            Toggle.AccessibleName = value;
        }
    }

    /// <summary>The plugin's icon.</summary>
    public string Glyph
    {
        get => Mark.Glyph;
        set => Mark.Glyph = value;
    }

    /// <summary>What the plugin does, in a line under its name.</summary>
    public string What
    {
        get => Summary.Text;
        set => Summary.Text = value;
    }

    public event RoutedEventHandler? Toggled
    {
        add => Toggle.Toggled += value;
        remove => Toggle.Toggled -= value;
    }

    /// <summary>The page it heads, whose frame it goes back in.</summary>
    public void OpenedIn(Page page) => _page = page;

    /// <summary>A plugin that is on has its card filled.</summary>
    public void ShowOn(bool on) => OnLevel.Share = on ? 1 : 0;

    public void ShowProblem(string title, string message) => (Problem.Title, Problem.Message, Problem.IsOpen) = (title, message, true);

    public void GoBack() => _page?.Frame.GoBack(new DrillInNavigationTransitionInfo());

    private void OnBack(object sender, RoutedEventArgs e) => GoBack();

    private void OnSizeChanged(object sender, SizeChangedEventArgs e)
    {
        var narrow = e.NewSize.Width < PageEdges.NarrowWidth;
        (Heading.FontSize, Heading.LineHeight) = narrow ? (40, 46) : (64, 68);
        Words.Padding = narrow ? new Thickness(23, 19, 15, 15) : new Thickness(35, 27, 23, 23);
    }
}
