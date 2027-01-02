using Ferry.Core.Browse;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Ferry.App.Pages;

/// <summary>
/// The lists the site has besides its latest albums, as its plugin names them: a choice each over the albums, after the
/// latest. A search is of the latest, so it goes back to those.
/// </summary>
public sealed partial class BrowserPage
{
    private IReadOnlyList<AlbumListing> _lists = [];

    /// <summary>The list chosen, by its id; null for the latest.</summary>
    private string? _list;

    /// <summary>A choice for each list there is now; with none besides the latest there is nothing to choose.</summary>
    private void ShowLists()
    {
        var lists = _app.Browse.Lists;
        if (lists.SequenceEqual(_lists))
            return;
        _lists = lists;
        ListChoices.Children.Clear();
        if (lists.Count > 0)
        {
            ListChoices.Children.Add(ListChoice(null, "Latest"));
            foreach (var list in lists)
                ListChoices.Children.Add(ListChoice(list.Id, list.Name));
        }
        ListChoices.Visibility = lists.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        ChooseList(lists.Any(list => list.Id == _list) ? _list : null);
    }

    private RadioButton ListChoice(string? id, string name)
    {
        // each page has a group of its own: another tab's choices aren't these
        var choice = new RadioButton { Content = name, Tag = id, GroupName = $"Lists{GetHashCode()}", Style = (Style)Application.Current.Resources["SegmentItemStyle"] };
        choice.Click += OnListChosen;
        return choice;
    }

    /// <summary>Mark a list as the one chosen; what shows is read by whoever asks.</summary>
    private void ChooseList(string? id)
    {
        _list = id;
        foreach (var choice in ListChoices.Children.OfType<RadioButton>())
            choice.IsChecked = (string?)choice.Tag == id;
        // the choice says which list it is
        AlbumsCaption.Visibility = id is null ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnListChosen(object sender, RoutedEventArgs e)
    {
        var id = (string?)((RadioButton)sender).Tag;
        if (id == _list && AlbumSearch.Text.Length == 0)
            return;
        _searchTimer?.Stop();
        AlbumSearch.Text = "";
        ChooseList(id);
        ShowAlbumCards([]); // another list's albums would look like this one's while it is read
        _ = ReadAlbumsAsync(more: false);
    }
}
