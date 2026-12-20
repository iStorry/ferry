using Ferry.Core.Files;
using Ferry.Core.Sites;

namespace Ferry.Core.Browse;

/// <summary>
/// A file to look at as it is, without downloading it: a video to play or a picture to see. It is where the file's site
/// said its bytes are, with what to send for them, as for a download; the PC fetches them as they are shown.
/// </summary>
/// <param name="Name">the file's name, as its site gives it</param>
/// <param name="Kind"><see cref="FileKind.Video"/> or <see cref="FileKind.Image"/></param>
/// <param name="Url">where the bytes are</param>
/// <param name="Referer">the referer the site expects, if any</param>
/// <param name="UserAgent">the user agent the address was got as, which the site may hold it to</param>
/// <param name="Cookie">what the site says to send with <paramref name="Url"/>, if anything</param>
/// <param name="ExpiresAt">when <paramref name="Url"/> stops working, if it does; asked for again after that</param>
/// <param name="Size">the file's size in bytes, when its site says it</param>
public sealed record MediaSource(string Name, FileKind Kind, Uri Url, Uri? Referer, string UserAgent, string? Cookie,
                                 DateTimeOffset? ExpiresAt, long? Size = null)
{
    // what a browser window plays: Edge plays H.264 and HEVC in these where the PC can, and VP9 and AV1 in WebM. A
    // Matroska file is played when its codecs are those of WebM or H.264; one that isn't says so in the window
    private static readonly HashSet<string> Videos = new(StringComparer.OrdinalIgnoreCase) { ".mp4", ".m4v", ".mov", ".webm", ".mkv" };

    private static readonly HashSet<string> Pictures = new(StringComparer.OrdinalIgnoreCase) { ".jpg", ".jpeg", ".png", ".gif", ".webp", ".avif", ".bmp" };

    /// <summary>What a file of this name is to look at: a video, a picture, or null when it is neither a window shows.</summary>
    public static FileKind? KindOf(string name)
    {
        var extension = Path.GetExtension(name);
        return Videos.Contains(extension) ? FileKind.Video : Pictures.Contains(extension) ? FileKind.Image : null;
    }

    /// <summary>Whether a file of this name can be looked at without downloading it.</summary>
    public static bool IsViewable(string name) => KindOf(name) is not null;

    /// <summary>A file its site has resolved, to look at.</summary>
    /// <exception cref="StageException">it is a web page, comes by other means than the web, or is neither a video nor a picture (<see cref="Stage.Link"/>)</exception>
    public static MediaSource From(ResolvedFile file)
    {
        if (file.IsWebPage || file.Transport is not null || !LinkProbe.IsWebLink(file.Url))
            throw new StageException(Stage.Link, $"{file.Name} can't be shown here, only downloaded.");
        if (KindOf(file.Name) is not { } kind)
            throw new StageException(Stage.Link, $"{file.Name} is neither a video nor a picture Ferry can show. Download it instead.");
        return new MediaSource(file.Name, kind, file.Url, file.Referer, file.UserAgent, file.Cookie, file.ExpiresAt, file.Size);
    }
}
