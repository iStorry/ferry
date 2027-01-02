using Ferry.App.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Animation;

namespace Ferry.App.Pages;

/// <summary>The top of a plugin's page. The page says what it is, what is on its switch and its facts; the way back and the card are kept here.</summary>
public sealed partial class PluginHeader : UserControl
{
    private Page? _page;
    private bool _on;

    public PluginHeader()
    {
        InitializeComponent();
        Loaded += (_, _) => BackButton.Focus(FocusState.Programmatic); // or it goes to the first thing that can take it, the box at the top
        ActualThemeChanged += (_, _) => ShowOn(_on);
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

    /// <summary>A plugin that is on has its tile in the accent.</summary>
    public void ShowOn(bool on)
    {
        _on = on;
        Mark.ShowOn(on, ActualTheme);
    }

    /// <summary>Short facts about how it stands, if there are any.</summary>
    public void ShowFacts(params IEnumerable<UIElement> facts)
    {
        Facts.Children.Clear();
        foreach (var fact in facts)
            Facts.Children.Add(fact);
        Facts.Visibility = Facts.Children.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    public void ShowProblem(string title, string message) => (Problem.Title, Problem.Message, Problem.IsOpen) = (title, message, true);

    public void GoBack() => _page?.Frame.GoBack(new DrillInNavigationTransitionInfo());

    private void OnBack(object sender, RoutedEventArgs e) => GoBack();
}
