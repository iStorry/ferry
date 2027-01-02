namespace Ferry.Core.Http;

/// <summary>Links whose files travel unencrypted, where anyone on the way can read and change them: http and ftp.</summary>
public static class PlainLinks
{
    /// <summary>Whether what <paramref name="url"/> leads to comes unencrypted. What stays on this machine crosses no network.</summary>
    public static bool IsPlain(Uri url) => (url.Scheme == Uri.UriSchemeHttp || url.Scheme == Uri.UriSchemeFtp) && !url.IsLoopback;

    /// <summary>The same address over https; null when there is none to try: it isn't an http link, or names a port, where https would be on another.</summary>
    public static Uri? Encrypted(Uri url) =>
        url.Scheme == Uri.UriSchemeHttp && url.IsDefaultPort && IsPlain(url) ? new UriBuilder(url) { Scheme = Uri.UriSchemeHttps, Port = -1 }.Uri : null;

    /// <summary>Why a file isn't downloaded when unencrypted ones are refused.</summary>
    public static StageException Refused(Uri url) =>
        new(Stage.Link, $"{url.Host} only gives this file unencrypted ({url.Scheme}), and Ferry is set to refuse that. Settings, Unencrypted links changes it.");
}
