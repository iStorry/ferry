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
/// it sees the server's address, as it does for downloads. A file that is on the server itself is read from there as the
/// window asks for it (<see cref="ServeFile"/>).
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
    private readonly ConcurrentDictionary<string, (Served File, long Order)> _files = new(StringComparer.Ordinal);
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
    public Uri Serve(MediaSource source, Func<CancellationToken, Task<MediaSource>>? again = null) =>
        AddressOf(Keep(_files, new FromSite(source, again)), source.Name);

    /// <summary>The address the window reads a file from that is read here, a part at a time, not from a site.</summary>
    /// <param name="read">opens the file at an offset, for so many bytes</param>
    public Uri ServeFile(string name, long size, Func<long, long, CancellationToken, Task<Stream>> read) =>
        AddressOf(Keep(_files, new FromFile(name, size, read)), name);

    /// <summary>
    /// The address the window reads a video from that is converted as it plays. It adds "?q=" with the quality and "&amp;at=" with the second
    /// to begin at; there is no range to ask for, as nothing knows how long what comes will be.
    /// </summary>
    /// <param name="open">starts converting, for a quality and a second</param>
    public Uri ServeConverted(string name, Func<int, double, CancellationToken, Task<Stream>> open) =>
        AddressOf(Keep(_files, new Converted(open)), name);

    private Uri AddressOf(string secret, string name) =>
        new(string.Create(CultureInfo.InvariantCulture, $"http://127.0.0.1:{Port}/{secret}/{Uri.EscapeDataString(name)}"));

    /// <summary>Keep one more under a secret of its own; past <see cref="MaxFiles"/> the oldest goes.</summary>
    private string Keep<T>(ConcurrentDictionary<string, (T, long Order)> kept, T one)
    {
        if (kept.Count >= MaxFiles)
        {
            foreach (var old in kept.OrderBy(pair => pair.Value.Order).Take(kept.Count - MaxFiles + 1).ToList())
                kept.TryRemove(old.Key, out _);
        }
        var secret = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16));
        kept[secret] = (one, Interlocked.Increment(ref _order));
        return secret;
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
    public Uri ServePage(string html) => AddressOf(Keep(_pages, html), "");

    private async Task AcceptAsync(CancellationToken stop)
    {
        while (!stop.IsCancellationRequested)
        {
            Socket socket;
            try
            {
                socket = await _listener.AcceptSocketAsync(stop);
            }
            catch (SocketException e) when (e.SocketErrorCode is SocketError.ConnectionReset or SocketError.ConnectionAborted)
            {
                continue; // gone before it was taken: the next one is waited for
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
            await (served.File switch
            {
                FromFile file => ReadAsync(stream, request, file, stop),
                Converted converted => ConvertAsync(stream, request, converted, stop),
                _ => RelayAsync(stream, request, (FromSite)served.File, stop),
            });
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
            // a new address couldn't be had, or the file on the server can't be read
            await TryWriteStatusAsync(stream, HttpStatusCode.BadGateway, stop);
        }
        catch (HostKeyChangedException)
        {
            await TryWriteStatusAsync(stream, HttpStatusCode.BadGateway, stop);
        }
    }

    /// <summary>The part of a file the window asked for, or all of it.</summary>
    private static async Task ReadAsync(NetworkStream stream, Request request, FromFile file, CancellationToken stop)
    {
        var part = request.PartOf(file.Size);
        if (part is var (start, end) && start >= end)
        {
            await stream.WriteAsync(Encoding.ASCII.GetBytes(string.Create(CultureInfo.InvariantCulture,
                $"HTTP/1.1 416 Range Not Satisfiable\r\nContent-Range: bytes */{file.Size}\r\nContent-Length: 0\r\nConnection: close\r\n\r\n")), stop);
            return;
        }
        var (from, to) = part ?? (0, file.Size);
        // opened before the answer starts, so that a file that can't be read is an error and not an empty video
        await using var body = request.Method == "GET" && to > from ? await file.Read(from, to - from, stop) : Stream.Null;
        var head = new StringBuilder();
        head.Append(part is null ? "HTTP/1.1 200 OK\r\n" : "HTTP/1.1 206 Partial Content\r\n");
        head.Append(CultureInfo.InvariantCulture, $"Content-Type: {TypeOf(file.Name)}\r\nContent-Length: {to - from}\r\n");
        if (part is not null)
            head.Append(CultureInfo.InvariantCulture, $"Content-Range: bytes {from}-{to - 1}/{file.Size}\r\n");
        head.Append("Accept-Ranges: bytes\r\nCache-Control: no-store\r\nConnection: close\r\n\r\n");
        await stream.WriteAsync(Encoding.ASCII.GetBytes(head.ToString()), stop);
        try
        {
            await body.CopyToAsync(stream, 81920, stop);
        }
        catch (StageException)
        {
            // the connection to the server went part way: this one just ends short, and the window asks for the rest again
        }
    }

    /// <summary>A video as it is converted, in chunks: one that breaks off has no last chunk, which the window takes for a failure and not its end.</summary>
    private static async Task ConvertAsync(NetworkStream stream, Request request, Converted file, CancellationToken stop)
    {
        if (!int.TryParse(request.Query("q"), NumberStyles.None, CultureInfo.InvariantCulture, out var quality)
            || !double.TryParse(request.Query("at"), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var at))
        {
            await WriteStatusAsync(stream, HttpStatusCode.BadRequest, stop);
            return;
        }
        var buffer = new byte[64 << 10];
        await using var body = request.Method == "GET" ? await file.Open(quality, at, stop) : Stream.Null;
        // read before the answer starts, so that a video that can't be converted is an error and not an empty one
        var read = await body.ReadAsync(buffer, stop);
        await stream.WriteAsync("HTTP/1.1 200 OK\r\nContent-Type: video/mp4\r\nTransfer-Encoding: chunked\r\nCache-Control: no-store\r\nConnection: close\r\n\r\n"u8.ToArray(), stop);
        try
        {
            for (; read > 0; read = await body.ReadAsync(buffer, stop))
            {
                await stream.WriteAsync(Encoding.ASCII.GetBytes(string.Create(CultureInfo.InvariantCulture, $"{read:x}\r\n")), stop);
                await stream.WriteAsync(buffer.AsMemory(0, read), stop);
                await stream.WriteAsync("\r\n"u8.ToArray(), stop);
            }
            if (request.Method == "GET")
                await stream.WriteAsync("0\r\n\r\n"u8.ToArray(), stop);
        }
        catch (StageException)
        {
            // it broke off part way: no last chunk
        }
    }

    private async Task RelayAsync(NetworkStream stream, Request request, FromSite served, CancellationToken stop)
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
            : TypeOf(source.Name);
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

    private static string TypeOf(string name) => Types.GetValueOrDefault(Path.GetExtension(name), "application/octet-stream");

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

    private abstract class Served;

    /// <summary>A file read here, a part at a time.</summary>
    private sealed class FromFile(string name, long size, Func<long, long, CancellationToken, Task<Stream>> read) : Served
    {
        public string Name { get; } = name;

        public long Size { get; } = size;

        public Func<long, long, CancellationToken, Task<Stream>> Read { get; } = read;
    }

    /// <summary>A video made smaller as it is read.</summary>
    private sealed class Converted(Func<int, double, CancellationToken, Task<Stream>> open) : Served
    {
        public Func<int, double, CancellationToken, Task<Stream>> Open { get; } = open;
    }

    /// <summary>A file on a site, with how to get a new address for it, once at a time.</summary>
    private sealed class FromSite(MediaSource source, Func<CancellationToken, Task<MediaSource>>? again) : Served
    {
        private readonly Lock _lock = new();

        // the one asking for a new address now; the window's requests at the same moment all wait for it
        private Task<MediaSource>? _renewing;

        public MediaSource Source { get; private set; } = source;

        public Func<CancellationToken, Task<MediaSource>>? Again { get; } = again;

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
        /// <summary>What the address says after its "?" for <paramref name="name"/>; null when it says nothing.</summary>
        public string? Query(string name) => Path.Split('?') is [_, var query]
            ? query.Split('&').Where(part => part.StartsWith(name + "=", StringComparison.Ordinal)).Select(part => part[(name.Length + 1)..]).FirstOrDefault()
            : null;

        /// <summary>
        /// The bytes asked for of a file of <paramref name="size"/>, from the first up to but not with the last; nothing between them
        /// when they are past its end. Null for all of it: no range, or one not worth understanding (several at once).
        /// </summary>
        public (long From, long To)? PartOf(long size)
        {
            if (Range?["bytes=".Length..].Split('-') is not [var first, var last])
                return null;
            static bool Reads(string text, out long value) => long.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out value);
            if (first.Length == 0)
                return Reads(last, out var end) ? (Math.Max(0, size - end), size) : null;
            if (!Reads(first, out var from))
                return null;
            if (last.Length == 0)
                return (from, size);
            return Reads(last, out var to) && to >= from ? (from, to < size ? to + 1 : size) : null;
        }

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
