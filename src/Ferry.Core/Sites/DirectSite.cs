using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using Ferry.Core.Http;

namespace Ferry.Core.Sites;

/// <summary>
/// Any plain web link: the link is the file, and the server says what it is called. An http link is asked for over https first, and
/// only taken as it is when that doesn't give the file.
/// </summary>
/// <param name="refuseUnencrypted">what its site only has over http isn't asked for at all</param>
public sealed class DirectSite(HttpFetcher http, string userAgent, bool refuseUnencrypted = false) : ISite
{
    // a firewall that says nothing mustn't hold up every link to a site without https
    private static readonly TimeSpan EncryptedWait = TimeSpan.FromSeconds(8);
    private static readonly TimeSpan AskAgainAfter = TimeSpan.FromMinutes(10);

    private readonly ConcurrentDictionary<string, DateTimeOffset> _silent = new(StringComparer.OrdinalIgnoreCase); // hosts that didn't answer over https, and when
    private readonly ConcurrentDictionary<string, bool> _encrypted = new(StringComparer.Ordinal); // files that came over https

    public const string SiteId = "direct";

    public string Id => SiteId;

    public string Name => "Plain link";

    public bool Claims(Uri link) => LinkProbe.IsWebLink(link);

    public bool TryParseFile(Uri link, [NotNullWhen(true)] out FileLink? file, [NotNullWhen(false)] out string? reason)
    {
        // the part after # never reaches the server
        file = new FileLink(SiteId, link, new UriBuilder(link) { Fragment = "" }.Uri.ToString());
        reason = null;
        return true;
    }

    public async Task<ResolvedFile> ResolveAsync(FileLink file, RequestDetails details, CancellationToken cancel)
    {
        if (PlainLinks.Encrypted(file.Original) is { } encrypted)
        {
            // it came that way before: whoever is in the way now mustn't get it sent unencrypted by blocking https
            if (_encrypted.ContainsKey(file.Key))
                return await LinkProbe.ResolveAsync(http, userAgent, file, encrypted, details, cancel);
            if (await TryEncryptedAsync(file, encrypted, details, cancel) is { } found)
            {
                // many servers show a page over https for any address they don't know: it is the file only if it is one over http too
                if (found.IsWebPage && !refuseUnencrypted
                    && await LinkProbe.ResolveAsync(http, userAgent, file, file.Original, details, cancel) is { IsWebPage: false } plain)
                    return plain;
                _encrypted[file.Key] = true;
                return found;
            }
        }
        if (refuseUnencrypted && PlainLinks.IsPlain(file.Original))
            throw PlainLinks.Refused(file.Original);
        return await LinkProbe.ResolveAsync(http, userAgent, file, file.Original, details, cancel);
    }

    /// <summary>What is there over https; null when nothing is.</summary>
    private async Task<ResolvedFile?> TryEncryptedAsync(FileLink file, Uri encrypted, RequestDetails details, CancellationToken cancel)
    {
        if (!refuseUnencrypted && _silent.TryGetValue(encrypted.Host, out var at) && DateTimeOffset.UtcNow - at < AskAgainAfter)
            return null;
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        limit.CancelAfter(EncryptedWait);
        try
        {
            return await LinkProbe.ResolveOnceAsync(http, userAgent, file, encrypted, details, limit.Token);
        }
        catch (StageException e)
        {
            if (e.Status is null)
                _silent[encrypted.Host] = DateTimeOffset.UtcNow;
            return null;
        }
        catch (OperationCanceledException) when (!cancel.IsCancellationRequested)
        {
            _silent[encrypted.Host] = DateTimeOffset.UtcNow;
            return null;
        }
    }
}
