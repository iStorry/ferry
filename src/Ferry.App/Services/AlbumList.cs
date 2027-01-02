using Ferry.Core;
using Ferry.Core.Browse;

namespace Ferry.App.Services;

/// <summary>The albums read so far for one Browser tab: the latest, those its search finds, or another of the site's lists, a page at a time. Used on the UI thread only.</summary>
public sealed class AlbumList(BrowseHost browse)
{
    private List<AlbumCard>? _albums;
    private int _page;

    /// <summary>The albums read so far for <see cref="Search"/>, or null before any.</summary>
    public IReadOnlyList<AlbumCard>? Albums => _albums;

    /// <summary>What <see cref="Albums"/> were searched for; "" for the latest.</summary>
    public string Search { get; private set; } = "";

    /// <summary>The site's list they are on, by its id; null for the latest and for a search.</summary>
    public string? List { get; private set; }

    /// <summary>The last page read was the last there is.</summary>
    public bool Ended { get; private set; }

    /// <summary>
    /// Read the first page of albums for <paramref name="search"/> or of <paramref name="list"/>, or with <paramref name="more"/> the next page of
    /// those read before. Returns the albums it adds: an album the site moved onto the next page while it was
    /// read is there once.
    /// </summary>
    /// <param name="fresh">read the page again even when it was read lately (<see cref="BrowseHost.ListKeep"/>)</param>
    /// <exception cref="StageException">it can't be read now, or couldn't be</exception>
    public async Task<IReadOnlyList<AlbumCard>> ReadAsync(string search, bool more, CancellationToken cancel, bool fresh = false, string? list = null)
    {
        (search, list, var page) = more && _albums is not null ? (Search, List, _page + 1) : (search.Trim(), list, 1);
        var read = await browse.ListPageAsync(new AlbumQuery(search, page) { List = list }, fresh, cancel);
        var albums = page == 1 || _albums is null ? [] : _albums;
        var known = albums.Select(album => album.Link.Slug).ToHashSet(StringComparer.Ordinal);
        var added = read.Where(album => known.Add(album.Link.Slug)).ToList();
        albums.AddRange(added);
        _albums = albums;
        (Search, List, _page) = (search, list, page);
        // a page shows up to its site's count (18 of 20, say), so only a page with none, or none new, is past the last
        Ended = read.Count == 0 || (page > 1 && added.Count == 0);
        return added;
    }
}
