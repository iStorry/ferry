using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using Ferry.Core;
using Ferry.Core.Browse;
using Ferry.Core.Files;

namespace Ferry.Plugins.Server;

/// <summary>
/// Hands a browser window on this PC the videos and pictures it is to show, from an address on loopback. Each is fetched
/// from its site as it is read, with the referer, user agent and cookie the site asked for, which a page can't set, and a
/// range of it when the window asks for one, so a video starts at once and can be skipped through. The site is reached
/// either from this PC or through the server (a SOCKS proxy of <see cref="ServerConnection.OpenTunnelAsync"/>), so that
/// it sees the server's address, as it does for downloads.
/// </summary>
/// <remarks>
/// Only what was handed to it is served, each at an address with a secret in it, so another program on this PC can't use
/// it for anything else. It speaks just enough HTTP for a browser's GET and HEAD, one request per connection.
/// </remarks>
public sealed class MediaRelay : IAsyncDisposable
{
    // files kept at once; past this the oldest go
    private const int MaxFiles = 64;
    private const int MaxHead = 16 * 1024;
    private static readonly TimeSpan HeadWait = TimeSpan.FromSeconds(30);

    // a CDN that says its bytes are "octet-stream" is said to send what the name is, or the window won't play it
    private static readonly Dictionary<string, string> Types = new(StringComparer.OrdinalIgnoreCase)
    {
        [".mp4"] = "video/mp4",
        [".m4v"] = "video/mp4",
        [".mov"] = "video/quicktime",
        [".webm"] = "video/webm",
        [".mkv"] = "video/x-matroska",
        [".jpg"] = "image/jpeg",
        [".jpeg"] = "image/jpeg",
        [".png"] = "image/png",
        [".gif"] = "image/gif",
        [".webp"] = "image/webp",
        [".avif"] = "image/avif",
        [".bmp"] = "image/bmp",
    };

    private readonly TcpListener _listener;
    private readonly HttpClient _http;
    private readonly CancellationTokenSource _stop = new();
    private readonly ConcurrentDictionary<string, Served> _files = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, (string Html, long Order)> _pages = new(StringComparer.Ordinal);
    private readonly Task _accepting;
    private long _order;

    /// <param name="proxyPort">a SOCKS5 proxy on loopback to reach sites through (the server's); null to reach them from this PC</param>
    public MediaRelay(int? proxyPort = null)
    {
        var handler = new SocketsHttpHandler
        {
            // socks5 sends the name, so the server looks it up, as it does for its downloads
            Proxy = proxyPort is { } port ? new WebProxy(new Uri(string.Create(CultureInfo.InvariantCulture, $"socks5://127.0.0.1:{port}"))) : null,
            UseProxy = proxyPort is not null,
            UseCookies = false,
            AutomaticDecompression = DecompressionMethods.None,
            ConnectTimeout = TimeSpan.FromSeconds(30),
        };
        _http = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
        _listener = new TcpListener(IPAddress.Loopback, 0);
        _listener.Start();
        Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        ThroughProxy = proxyPort is not null;
        _accepting = AcceptAsync(_stop.Token);
    }

    /// <summary>The port on 127.0.0.1 it listens on.</summary>
    public int Port { get; }

    /// <summary>Sites are reached through a proxy (the server), not from this PC.</summary>
    public bool ThroughProxy { get; }

    /// <summary>
    /// The address the window reads <paramref name="source"/> from. When its address has run out, or its site refuses it,
    /// <paramref name="again"/> is asked once for a new one.
    /// </summary>
    public Uri Serve(MediaSource source, Func<CancellationToken, Task<MediaSource>>? again = null)
    {
        var secret = Secret();
        if (_files.Count >= MaxFiles)
        {
            foreach (var old in _files.OrderBy(pair => pair.Value.Order).Take(_files.Count - MaxFiles + 1).ToList())
                _files.TryRemove(old.Key, out _);
        }
        _files[secret] = new Served(source, again, Interlocked.Increment(ref _order));
        var name = Uri.EscapeDataString(source.Name);
        return new Uri(string.Create(CultureInfo.InvariantCulture, $"http://127.0.0.1:{Port}/{secret}/{name}"));
    }

    /// <summary>
    /// Whether <paramref name="address"/>, from <see cref="Serve"/>, is still served: only so many are kept, and the
    /// oldest go.
    /// </summary>
    public bool Serves(Uri address) =>
        address.IsLoopback && address.Port == Port && address.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries) is [var secret, ..]
        && _files.ContainsKey(secret);

    /// <summary>
    /// The address of a page that shows what <see cref="Serve"/> handed over: from here too, so that the window reads
    /// the file from the page's own site, as any browser lets a page do.
    /// </summary>
    public Uri ServePage(string html)
    {
        var secret = Secret();
        if (_pages.Count >= MaxFiles)
        {
            foreach (var old in _pages.OrderBy(pair => pair.Value.Order).Take(_pages.Count - MaxFiles + 1).ToList())
                _pages.TryRemove(old.Key, out _);
        }
        _pages[secret] = (html, Interlocked.Increment(ref _order));
        return new Uri(string.Create(CultureInfo.InvariantCulture, $"http://127.0.0.1:{Port}/{secret}/"));
    }

    private static string Secret() => Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16));

    private async Task AcceptAsync(CancellationToken stop)
    {
        while (!stop.IsCancellationRequested)
        {
            Socket socket;
            try
            {
                socket = await _listener.AcceptSocketAsync(stop);
            }
            catch (Exception e) when (e is OperationCanceledException or ObjectDisposedException or SocketException)
            {
                return;
            }
            _ = AnswerAsync(socket, stop);
        }
    }

    private async Task AnswerAsync(Socket socket, CancellationToken stop)
    {
        using var _ = socket;
        await using var stream = new NetworkStream(socket, ownsSocket: false);
        try
        {
            using var wait = CancellationTokenSource.CreateLinkedTokenSource(stop);
            wait.CancelAfter(HeadWait);
            var head = await ReadHeadAsync(stream, wait.Token);
            if (head is null || !Request.TryParse(head, out var request))
            {
                await WriteStatusAsync(stream, HttpStatusCode.BadRequest, stop);
                return;
            }
            if (request.Method is not ("GET" or "HEAD"))
            {
                await WriteStatusAsync(stream, HttpStatusCode.MethodNotAllowed, stop);
                return;
            }
            var secret = request.Path.TrimStart('/').Split('/')[0];
            if (_pages.TryGetValue(secret, out var page))
            {
                await WritePageAsync(stream, request, page.Html, stop);
                return;
            }
            if (!_files.TryGetValue(secret, out var served))
            {
                await WriteStatusAsync(stream, HttpStatusCode.NotFound, stop);
                return;
            }
            await RelayAsync(stream, request, served, stop);
        }
        catch (Exception e) when (e is IOException or SocketException or OperationCanceledException or ObjectDisposedException)
        {
            // the window stopped reading (skipped ahead, closed) or the relay is closing
        }
        catch (HttpRequestException)
        {
            // the site couldn't be reached: the window says it couldn't load
            await TryWriteStatusAsync(stream, HttpStatusCode.BadGateway, stop);
        }
        catch (StageException)
        {
            // a new address couldn't be had
            await TryWriteStatusAsync(stream, HttpStatusCode.BadGateway, stop);
        }
    }

    private async Task RelayAsync(NetworkStream stream, Request request, Served served, CancellationToken stop)
    {
        var source = served.Source;
        if (source.ExpiresAt is { } expires && expires <= DateTimeOffset.UtcNow && served.Again is { } again)
            source = await served.RenewAsync(again, stop);
        var response = await SendAsync(source, request, stop);
        try
        {
            if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden or HttpStatusCode.Gone && served.Again is { } renew)
            {
                response.Dispose();
                response = null;
                source = await served.RenewAsync(renew, stop);
                response = await SendAsync(source, request, stop);
            }
            await WriteResponseAsync(stream, request, source, response, stop);
        }
        finally
        {
            response?.Dispose();
        }
    }

    private Task<HttpResponseMessage> SendAsync(MediaSource source, Request request, CancellationToken stop)
    {
        var upstream = new HttpRequestMessage(request.Method == "HEAD" ? HttpMethod.Head : HttpMethod.Get, source.Url);
        upstream.Headers.TryAddWithoutValidation("User-Agent", source.UserAgent);
        upstream.Headers.Accept.ParseAdd(source.Kind == FileKind.Image ? "image/avif,image/webp,image/*,*/*;q=0.8" : "*/*");
        if (source.Referer is { } referer)
            upstream.Headers.Referrer = referer;
        if (source.Cookie is { Length: > 0 } cookie)
            upstream.Headers.TryAddWithoutValidation("Cookie", cookie);
        if (request.Range is { } range)
            upstream.Headers.TryAddWithoutValidation("Range", range);
        return SendDisposingAsync(upstream, stop);
    }

    private async Task<HttpResponseMessage> SendDisposingAsync(HttpRequestMessage upstream, CancellationToken stop)
    {
        using (upstream)
            return await _http.SendAsync(upstream, HttpCompletionOption.ResponseHeadersRead, stop);
    }

    private static async Task WriteResponseAsync(NetworkStream stream, Request request, MediaSource source, HttpResponseMessage response,
                                                 CancellationToken stop)
    {
        var content = response.Content.Headers;
        var type = content.ContentType?.MediaType is { Length: > 0 } given && !given.Equals("application/octet-stream", StringComparison.OrdinalIgnoreCase)
            ? content.ContentType.ToString()
            : Types.GetValueOrDefault(Path.GetExtension(source.Name), "application/octet-stream");
        var head = new StringBuilder();
        head.Append(CultureInfo.InvariantCulture, $"HTTP/1.1 {(int)response.StatusCode} {Reason(response.StatusCode)}\r\n");
        head.Append(CultureInfo.InvariantCulture, $"Content-Type: {type}\r\n");
        if (content.ContentLength is { } length)
            head.Append(CultureInfo.InvariantCulture, $"Content-Length: {length}\r\n");
        if (content.ContentRange is { } range)
            head.Append(CultureInfo.InvariantCulture, $"Content-Range: {range}\r\n");
        if (response.Headers.AcceptRanges.Count > 0 || content.ContentRange is not null)
            head.Append("Accept-Ranges: bytes\r\n");
        // never Content-Disposition: the site's says "download", and the window is to show it
        head.Append("Cache-Control: no-store\r\nConnection: close\r\n\r\n");
        await stream.WriteAsync(Encoding.ASCII.GetBytes(head.ToString()), stop);
        if (request.Method == "GET")
        {
            await using var body = await response.Content.ReadAsStreamAsync(stop);
            await body.CopyToAsync(stream, 81920, stop);
        }
    }

    private static async Task WritePageAsync(NetworkStream stream, Request request, string html, CancellationToken stop)
    {
        var body = Encoding.UTF8.GetBytes(html);
        // the page reads nothing from anywhere else, and runs only its own script
        var head = string.Create(CultureInfo.InvariantCulture, $"HTTP/1.1 200 OK\r\nContent-Type: text/html; charset=utf-8\r\nContent-Length: {body.Length}\r\n") +
            "Content-Security-Policy: default-src 'self'; script-src 'unsafe-inline'; style-src 'unsafe-inline'\r\n" +
            "Cache-Control: no-store\r\nConnection: close\r\n\r\n";
        await stream.WriteAsync(Encoding.ASCII.GetBytes(head), stop);
        if (request.Method == "GET")
            await stream.WriteAsync(body, stop);
    }

    private static string Reason(HttpStatusCode status) => status switch
    {
        HttpStatusCode.OK => "OK",
        HttpStatusCode.PartialContent => "Partial Content",
        HttpStatusCode.RequestedRangeNotSatisfiable => "Range Not Satisfiable",
        HttpStatusCode.NotFound => "Not Found",
        _ => "Relayed",
    };

    private static Task WriteStatusAsync(NetworkStream stream, HttpStatusCode status, CancellationToken stop) =>
        stream.WriteAsync(Encoding.ASCII.GetBytes(string.Create(CultureInfo.InvariantCulture,
            $"HTTP/1.1 {(int)status} {Reason(status)}\r\nContent-Length: 0\r\nConnection: close\r\n\r\n")), stop).AsTask();

    private static async Task TryWriteStatusAsync(NetworkStream stream, HttpStatusCode status, CancellationToken stop)
    {
        try
        {
            await WriteStatusAsync(stream, status, stop);
        }
        catch (Exception e) when (e is IOException or SocketException or OperationCanceledException or ObjectDisposedException)
        {
            // the window has gone, or a response had started
        }
    }

    /// <summary>The request's head, up to its blank line; null when it is too long or ends first.</summary>
    private static async Task<string?> ReadHeadAsync(NetworkStream stream, CancellationToken cancel)
    {
        var buffer = new byte[MaxHead];
        var read = 0;
        while (read < buffer.Length)
        {
            var got = await stream.ReadAsync(buffer.AsMemory(read), cancel);
            if (got == 0)
                return null;
            read += got;
            var end = buffer.AsSpan(0, read).IndexOf("\r\n\r\n"u8);
            if (end >= 0)
                return Encoding.ASCII.GetString(buffer, 0, end);
        }
        return null;
    }

    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync();
        _listener.Stop();
        try
        {
            await _accepting;
        }
        catch (OperationCanceledException)
        {
            // stopping
        }
        _files.Clear();
        _pages.Clear();
        _http.Dispose();
        _stop.Dispose();
    }

    /// <summary>A file handed over, with how to get a new address for it, once at a time.</summary>
    private sealed class Served(MediaSource source, Func<CancellationToken, Task<MediaSource>>? again, long order)
    {
        private readonly Lock _lock = new();

        // the one asking for a new address now; the window's requests at the same moment all wait for it
        private Task<MediaSource>? _renewing;

        public MediaSource Source { get; private set; } = source;

        public Func<CancellationToken, Task<MediaSource>>? Again { get; } = again;

        public long Order { get; } = order;

        /// <summary>A new address: asked for once, however many of the window's requests found the old one ran out.</summary>
        public Task<MediaSource> RenewAsync(Func<CancellationToken, Task<MediaSource>> again, CancellationToken cancel)
        {
            lock (_lock)
                return _renewing is { IsCompleted: false } pending ? pending : _renewing = RenewNowAsync(again, cancel);
        }

        private async Task<MediaSource> RenewNowAsync(Func<CancellationToken, Task<MediaSource>> again, CancellationToken cancel) =>
            Source = await again(cancel);
    }

    /// <summary>What a browser asked: its method, its path, and the range of the file it wants.</summary>
    internal sealed record Request(string Method, string Path, string? Range)
    {
        public static bool TryParse(string head, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out Request? request)
        {
            request = null;
            var lines = head.Split("\r\n");
            var first = lines[0].Split(' ');
            if (first.Length != 3 || !first[2].StartsWith("HTTP/1.", StringComparison.Ordinal) || !first[1].StartsWith('/'))
                return false;
            string? range = null;
            foreach (var line in lines.Skip(1))
            {
                var colon = line.IndexOf(':', StringComparison.Ordinal);
                if (colon > 0 && line.AsSpan(0, colon).Trim().Equals("Range", StringComparison.OrdinalIgnoreCase))
                    range = line[(colon + 1)..].Trim();
            }
            // only "bytes=…" goes on: anything else in it would be a header of its own to the site
            if (range is not null && (!range.StartsWith("bytes=", StringComparison.OrdinalIgnoreCase) || range.AsSpan().ContainsAny("\r\n")))
                range = null;
            request = new Request(first[0], first[1], range);
            return true;
        }
    }
}
