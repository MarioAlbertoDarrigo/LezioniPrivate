using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
#if WINDOWS
using Windows.Devices.Enumeration;
using Windows.Media.Core;
using Windows.Media.Devices;
using Windows.Media.Playback;
using Windows.Media.Streaming.Adaptive;
#endif

namespace PhoneBox.Agent;

internal static partial class HlsPlaylist
{
    internal const int MaxRedirects = 5;
    internal const int MaxManifestBytes = 2 * 1024 * 1024;
    private const int MaxVariantDepth = 3;

    private static readonly HttpClient SharedHttp = CreateClient();

    internal static HttpClient CreateClient(Func<bool>? allowInternet = null)
    {
        var handler = NetworkGuard.CreateHttpHandler(allowInternet ?? (() => NetworkGuard.IsInternetAllowed(null)), connectTimeout: TimeSpan.FromSeconds(5), pooledLifetime: TimeSpan.FromMinutes(5));
        var client = NetworkGuard.WrapHttpClient(handler, timeout: TimeSpan.FromSeconds(10));
        client.DefaultRequestHeaders.UserAgent.ParseAdd("PhoneBox/1.0");
        return client;
    }

    public static bool IsHlsUrl(Uri uri) =>
        uri.Scheme is "http" or "https"
        && uri.AbsolutePath.EndsWith(".m3u8", StringComparison.OrdinalIgnoreCase);

    public static bool IsHlsContentType(string? mediaType) =>
        mediaType is not null
        && (mediaType.Equals("application/vnd.apple.mpegurl", StringComparison.OrdinalIgnoreCase)
            || mediaType.Equals("application/x-mpegurl", StringComparison.OrdinalIgnoreCase)
            || mediaType.Equals("audio/mpegurl", StringComparison.OrdinalIgnoreCase)
            || mediaType.Equals("audio/x-mpegurl", StringComparison.OrdinalIgnoreCase));

    public static bool LooksLikeHlsManifest(string text)
    {
        var trimmed = text.AsSpan().TrimStart('\uFEFF').TrimStart();
        return trimmed.StartsWith("#EXTM3U", StringComparison.Ordinal)
            && (trimmed.Contains("#EXT-X-TARGETDURATION:", StringComparison.Ordinal)
                || trimmed.Contains("#EXT-X-STREAM-INF:", StringComparison.Ordinal));
    }

    public static bool MatchesAudioRenderDevice(string? deviceInterfaceId, string? mmDeviceId)
    {
        if (string.IsNullOrWhiteSpace(deviceInterfaceId) || string.IsNullOrWhiteSpace(mmDeviceId)) return false;
        var target = mmDeviceId.Trim();
        return deviceInterfaceId.Equals(target, StringComparison.OrdinalIgnoreCase)
            || deviceInterfaceId.Contains($"#{target}#", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Downloads and validates an HTTP(S) HLS manifest in full (no 512-byte truncation), including all redirect hops,
    /// variant playlists (<c>#EXT-X-STREAM-INF</c>), and segment/map/key resources (<c>#EXTINF</c>, <c>#EXT-X-MAP</c>,
    /// <c>#EXT-X-KEY</c>) through <see cref="NetworkGuard"/>.
    /// </summary>
    public static bool ProbeManifest(Uri uri, HttpClient? client = null, TimeSpan? timeout = null, bool? allowInternet = null)
    {
        if (uri.Scheme is not ("http" or "https")) return false;
        var effectiveAllow = allowInternet ?? (client is not null && !NetworkGuard.HasTestResolver
            ? true
            : NetworkGuard.IsInternetAllowed(null));
        var checkDns = !effectiveAllow || NetworkGuard.HasTestResolver || client is null || allowInternet.HasValue;
        using var owned = client is null ? CreateClient(() => effectiveAllow) : null;
        return ProbeManifestAsync(uri, client ?? owned ?? SharedHttp, timeout ?? TimeSpan.FromSeconds(6), effectiveAllow, checkDns).GetAwaiter().GetResult();
    }

    private static async Task<bool> ProbeManifestAsync(Uri uri, HttpClient http, TimeSpan timeout, bool allowInternet, bool checkDns)
    {
        try
        {
            using var cts = new CancellationTokenSource(timeout);
            return await ValidateAndProbeManifestGraphAsync(uri, http, allowInternet, checkDns, cts.Token, depth: 0).ConfigureAwait(false);
        }
        catch
        {
            return false;
        }
    }

    internal static async Task<bool> ValidateAndProbeManifestGraphAsync(
        Uri manifestUri,
        HttpClient http,
        bool allowInternet,
        bool checkDns,
        CancellationToken ct,
        int depth = 0,
        HashSet<string>? allowedGraphUrls = null,
        Lock? graphLock = null)
    {
        if (depth > MaxVariantDepth) return false;
        var (text, finalUri) = await FetchFullManifestTextAsync(manifestUri, http, allowInternet, checkDns, ct).ConfigureAwait(false);
        if (text is null || finalUri is null) return false;

        if (allowedGraphUrls is not null)
        {
            if (graphLock is not null)
            {
                lock (graphLock)
                {
                    allowedGraphUrls.Add(manifestUri.AbsoluteUri);
                    allowedGraphUrls.Add(finalUri.AbsoluteUri);
                }
            }
            else
            {
                allowedGraphUrls.Add(manifestUri.AbsoluteUri);
                allowedGraphUrls.Add(finalUri.AbsoluteUri);
            }
        }

        if (!checkDns) return true;

        var refs = ExtractManifestReferences(text);
        foreach (var item in refs)
        {
            if (!Uri.TryCreate(finalUri, item.RawUri, out var resolvedUri)
                || resolvedUri.Scheme is not ("http" or "https")
                || !string.IsNullOrEmpty(resolvedUri.UserInfo))
                return false;

            await NetworkGuard.ResolveAddressesAsync(resolvedUri.OriginalString, allowInternet, ct: ct).ConfigureAwait(false);

            if (allowedGraphUrls is not null)
            {
                if (graphLock is not null) lock (graphLock) allowedGraphUrls.Add(resolvedUri.AbsoluteUri);
                else allowedGraphUrls.Add(resolvedUri.AbsoluteUri);
            }

            if (item.IsVariantPlaylist || IsHlsUrl(resolvedUri))
            {
                if (!await ValidateAndProbeManifestGraphAsync(resolvedUri, http, allowInternet, checkDns: true, ct, depth + 1, allowedGraphUrls, graphLock).ConfigureAwait(false))
                    return false;
            }
            else
            {
                // Probe the segment / map / key resource through NetworkGuard, manually following and validating any 30x redirects
                using var segRes = await SendFollowingValidatedRedirectsAsync(http, resolvedUri, allowInternet, checkDns: true, ct).ConfigureAwait(false);
                if (segRes is null || !segRes.IsSuccessStatusCode)
                    return false;
                if (allowedGraphUrls is not null && segRes.RequestMessage?.RequestUri is { } segFinal)
                {
                    if (graphLock is not null) lock (graphLock) allowedGraphUrls.Add(segFinal.AbsoluteUri);
                    else allowedGraphUrls.Add(segFinal.AbsoluteUri);
                }
            }
        }

        return true;
    }

    internal readonly record struct ManifestReference(string RawUri, bool IsVariantPlaylist);

    [GeneratedRegex(@"URI=""([^""]+)""", RegexOptions.IgnoreCase)]
    private static partial Regex UriAttributeRegex();

    internal static List<ManifestReference> ExtractManifestReferences(string manifestText)
    {
        var list = new List<ManifestReference>();
        var expectVariantNext = false;
        foreach (var rawLine in manifestText.Split('\n'))
        {
            var line = rawLine.Trim();
            if (line.Length == 0) continue;
            if (line.StartsWith('#'))
            {
                var isIframeVariant = line.StartsWith("#EXT-X-I-FRAME-STREAM-INF", StringComparison.OrdinalIgnoreCase);
                foreach (Match match in UriAttributeRegex().Matches(line))
                {
                    var attrUri = match.Groups[1].Value.Trim();
                    if (attrUri.Length > 0)
                        list.Add(new ManifestReference(attrUri, IsVariantPlaylist: isIframeVariant || attrUri.EndsWith(".m3u8", StringComparison.OrdinalIgnoreCase)));
                }
                if (line.StartsWith("#EXT-X-STREAM-INF", StringComparison.OrdinalIgnoreCase))
                    expectVariantNext = true;
                continue;
            }

            list.Add(new ManifestReference(line, IsVariantPlaylist: expectVariantNext || line.EndsWith(".m3u8", StringComparison.OrdinalIgnoreCase)));
            expectVariantNext = false;
        }
        return list;
    }

    internal static async Task<(string? Text, Uri? FinalUri)> FetchFullManifestTextAsync(
        Uri uri,
        HttpClient http,
        bool allowInternet,
        bool checkDns,
        CancellationToken ct)
    {
        using var response = await SendFollowingValidatedRedirectsAsync(http, uri, allowInternet, checkDns, ct).ConfigureAwait(false);
        if (response is null || !response.IsSuccessStatusCode) return (null, null);

        var finalUri = response.RequestMessage?.RequestUri ?? uri;
        await using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        using var reg = ct.Register(static s => ((IDisposable)s!).Dispose(), response);

        // Read the first small header chunk to verify the stream begins with #EXTM3U before reading the entire manifest
        // (so an infinite binary MP3/AAC stream of 0xFF bytes stops immediately on the first chunk).
        var head = new byte[64];
        var headLen = 0;
        while (headLen < head.Length)
        {
            var r = await stream.ReadAsync(head.AsMemory(headLen), ct).ConfigureAwait(false);
            if (r <= 0) break;
            headLen += r;
        }
        if (headLen == 0) return (null, null);

        var headText = Encoding.UTF8.GetString(head.AsSpan(0, headLen)).TrimStart('\uFEFF').TrimStart();
        if (!headText.StartsWith("#EXTM3U", StringComparison.Ordinal))
            return (null, null);

        // Read the ENTIRE manifest to EOF (up to MaxManifestBytes = 2 MB; no 512-byte truncation!).
        using var ms = new MemoryStream();
        ms.Write(head, 0, headLen);
        var buf = new byte[8192];
        while (true)
        {
            var r = await stream.ReadAsync(buf, ct).ConfigureAwait(false);
            if (r <= 0) break;
            if (ms.Length + r > MaxManifestBytes) return (null, null);
            ms.Write(buf, 0, r);
        }

        var fullText = Encoding.UTF8.GetString(ms.GetBuffer(), 0, (int)ms.Length);
        var isManifest = LooksLikeHlsManifest(fullText)
            || (IsHlsContentType(response.Content.Headers.ContentType?.MediaType)
                && fullText.AsSpan().TrimStart('\uFEFF').TrimStart().StartsWith("#EXTM3U", StringComparison.Ordinal)
                && fullText.Contains("#EXT-X-", StringComparison.Ordinal));
        return isManifest ? (fullText, finalUri) : (null, null);
    }

    internal static async Task<HttpResponseMessage?> SendFollowingValidatedRedirectsAsync(
        HttpClient http,
        Uri uri,
        bool allowInternet,
        bool checkDns,
        CancellationToken ct)
    {
        var currentUri = uri;
        for (var hop = 0; ; hop++)
        {
            if (currentUri.Scheme is not ("http" or "https") || !string.IsNullOrEmpty(currentUri.UserInfo))
                throw new NetworkGuard.NotLocalException("disallowed URI scheme or credentials");

            if (checkDns)
                await NetworkGuard.ResolveAddressesAsync(currentUri.OriginalString, allowInternet, ct: ct).ConfigureAwait(false);

            using var request = new HttpRequestMessage(HttpMethod.Get, currentUri);
            var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            var code = (int)response.StatusCode;
            if (code is 301 or 302 or 303 or 307 or 308)
            {
                var loc = response.Headers.Location;
                response.Dispose();
                if (hop >= MaxRedirects || loc is null)
                    return null;
                var nextUri = loc.IsAbsoluteUri ? loc : new Uri(currentUri, loc);
                if (nextUri.Scheme is not ("http" or "https") || !string.IsNullOrEmpty(nextUri.UserInfo))
                    throw new NetworkGuard.NotLocalException("redirected to a disallowed URI");
                currentUri = nextUri;
                continue;
            }
            response.RequestMessage ??= new HttpRequestMessage(HttpMethod.Get, currentUri);
            response.RequestMessage.RequestUri = currentUri;
            return response;
        }
    }

    private static readonly HashSet<string> AllowedHlsExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".ts", ".aac", ".m4s", ".mp4", ".m4a", ".m3u8", ".key", ".mp3", ".ogg", ".flac", ".wav", ".vtt", ".cmfv", ".cmfa",
    };

    internal static string SafeExtensionFor(Uri uri, bool isVariant)
    {
        if (isVariant) return ".m3u8";
        var ext = Path.GetExtension(uri.AbsolutePath);
        return !string.IsNullOrEmpty(ext) && AllowedHlsExtensions.Contains(ext)
            ? ext.ToLowerInvariant()
            : ".ts";
    }
}

/// <summary>
/// Loopback HTTP/1.1 proxy on <c>127.0.0.1</c> for HLS manifests/variants/segments and direct audio streams
/// (<c>B2</c> + <c>Bloccante 2</c> + <c>Minore 1/2</c>):
/// <list type="bullet">
/// <item>Uses <see cref="NetworkGuard.CreateLoopbackTcpListener"/> directly on <c>127.0.0.1</c> (0 local hostname DNS queries).</item>
/// <item>Generates a per-session 32-hex cryptographic token (<see cref="SessionToken"/>) embedded in opaque paths
/// <c>/s/&lt;token&gt;/&lt;id&gt;&lt;ext&gt;</c> that preserve the original resource extension (<c>.ts</c>, <c>.aac</c>,
/// <c>.m4s</c>, <c>.mp4</c>, <c>.m3u8</c>, <c>.key</c>) for <c>ffmpeg 7.1</c> <c>allowed_segment_extensions</c>.</item>
/// <item>Maintains a strict session-scoped map <c>id -&gt; URL</c> limited to the validated manifest graph of the session;
/// any missing/invalid token or unknown/out-of-graph resource returns <c>403 Forbidden</c>.</item>
/// </list>
/// </summary>
internal sealed class HlsLoopbackProxy : IDisposable
{
    private readonly TcpListener _listener;
    private readonly HttpClient? _ownedHttp;
    private readonly HttpClient _http;
    private readonly Func<bool> _allowInternet;
    private readonly HashSet<string> _allowedGraphUrls;
    private readonly Dictionary<string, Uri> _idToUrl = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _urlToId = new(StringComparer.Ordinal);
    private readonly Lock _graphLock;
    private int _nextId;
    private readonly CancellationTokenSource _stop = new();
    private readonly Task _serveTask;

    public string SessionToken { get; }
    public Uri LocalRootUri { get; }
    public Uri LocalManifestUri { get; }
    public Uri LocalStreamUri { get; }

    public IReadOnlyCollection<string> AllowedGraphUrls
    {
        get { lock (_graphLock) return _allowedGraphUrls.ToArray(); }
    }

    private HlsLoopbackProxy(
        TcpListener listener,
        int port,
        string sessionToken,
        HttpClient http,
        HttpClient? ownedHttp,
        Func<bool> allowInternet,
        HashSet<string> allowedGraphUrls,
        Lock graphLock,
        Uri? sourceManifestUri,
        string? rawStreamUrl)
    {
        _listener = listener;
        SessionToken = sessionToken;
        _http = http;
        _ownedHttp = ownedHttp;
        _allowInternet = allowInternet;
        _allowedGraphUrls = allowedGraphUrls;
        _graphLock = graphLock;
        LocalRootUri = new Uri($"http://127.0.0.1:{port}/");
        LocalManifestUri = new Uri(LocalRootUri, $"s/{sessionToken}/manifest.m3u8");
        LocalStreamUri = new Uri(LocalRootUri, $"s/{sessionToken}/stream.mp3");
        if (sourceManifestUri is not null)
        {
            _idToUrl["manifest.m3u8"] = sourceManifestUri;
            _urlToId[sourceManifestUri.AbsoluteUri] = "manifest.m3u8";
        }
        _serveTask = Task.Run(() => ServeLoopAsync(sourceManifestUri, rawStreamUrl, _stop.Token));
    }

    public static async Task<HlsLoopbackProxy> StartForHlsAsync(
        Uri sourceManifestUri,
        Func<bool> allowInternet,
        HttpClient? client = null,
        CancellationToken ct = default)
    {
        var owned = client is null ? HlsPlaylist.CreateClient(allowInternet) : null;
        var http = client ?? owned!;
        var allowedGraph = new HashSet<string>(StringComparer.Ordinal);
        var graphLock = new Lock();
        try
        {
            var valid = await HlsPlaylist.ValidateAndProbeManifestGraphAsync(
                sourceManifestUri,
                http,
                allowInternet(),
                checkDns: true,
                ct,
                depth: 0,
                allowedGraphUrls: allowedGraph,
                graphLock: graphLock).ConfigureAwait(false);
            if (!valid)
                throw new NetworkGuard.NotLocalException("HLS manifest or segment validation failed under NetworkGuard");

            var sessionToken = RandomNumberGenerator.GetHexString(32, lowercase: true);
            var listener = NetworkGuard.CreateLoopbackTcpListener(0);
            listener.Start();
            var port = ((IPEndPoint)listener.LocalEndpoint).Port;
            return new HlsLoopbackProxy(listener, port, sessionToken, http, owned, allowInternet, allowedGraph, graphLock, sourceManifestUri, rawStreamUrl: null);
        }
        catch
        {
            owned?.Dispose();
            throw;
        }
    }

    public static async Task<HlsLoopbackProxy> StartForAudioStreamAsync(
        string rawStreamUrl,
        Func<bool> allowInternet,
        HttpClient? client = null,
        CancellationToken ct = default)
    {
        var owned = client is null ? NetworkGuard.CreateHttpClient(allowInternet, timeout: Timeout.InfiniteTimeSpan, connectTimeout: TimeSpan.FromSeconds(5)) : null;
        var http = client ?? owned!;
        var allowedGraph = new HashSet<string>(StringComparer.Ordinal);
        var graphLock = new Lock();
        try
        {
            using var verified = await NetworkGuard.ResolveVerifiedStreamAsync(
                rawStreamUrl,
                allowInternet(),
                client: http,
                openConnection: true,
                ct: ct).ConfigureAwait(false);
            allowedGraph.Add(verified.FinalUri.AbsoluteUri);
            var sessionToken = RandomNumberGenerator.GetHexString(32, lowercase: true);
            var listener = NetworkGuard.CreateLoopbackTcpListener(0);
            listener.Start();
            var port = ((IPEndPoint)listener.LocalEndpoint).Port;
            return new HlsLoopbackProxy(listener, port, sessionToken, http, owned, allowInternet, allowedGraph, graphLock, sourceManifestUri: null, rawStreamUrl: rawStreamUrl);
        }
        catch
        {
            owned?.Dispose();
            throw;
        }
    }

    private string RegisterOrGetOpaqueId(Uri resolvedUri, bool isVariant)
    {
        var abs = resolvedUri.AbsoluteUri;
        lock (_graphLock)
        {
            _allowedGraphUrls.Add(abs);
            if (_urlToId.TryGetValue(abs, out var existing))
                return existing;
            var ext = HlsPlaylist.SafeExtensionFor(resolvedUri, isVariant);
            var id = $"r{++_nextId}{ext}";
            _urlToId[abs] = id;
            _idToUrl[id] = resolvedUri;
            return id;
        }
    }

    internal string RewriteManifestToOpaquePaths(string manifestText, Uri manifestBaseUri)
    {
        string ProxyUrlFor(string rawRef, bool isVariant)
        {
            if (!Uri.TryCreate(manifestBaseUri, rawRef.Trim(), out var resolved))
                return "";
            var id = RegisterOrGetOpaqueId(resolved, isVariant);
            return new Uri(LocalRootUri, $"s/{SessionToken}/{id}").AbsoluteUri;
        }

        var sb = new StringBuilder(manifestText.Length + 256);
        var expectVariantNext = false;
        foreach (var rawLine in manifestText.Split('\n'))
        {
            var line = rawLine.TrimEnd('\r');
            var trimmed = line.Trim();
            if (trimmed.Length == 0)
            {
                sb.Append('\n');
                continue;
            }
            if (trimmed.StartsWith('#'))
            {
                var isIframeVariant = trimmed.StartsWith("#EXT-X-I-FRAME-STREAM-INF", StringComparison.OrdinalIgnoreCase);
                var rewrittenTag = Regex.Replace(line, @"URI=""([^""]+)""", m =>
                {
                    var val = m.Groups[1].Value;
                    var proxied = ProxyUrlFor(val, isIframeVariant || val.EndsWith(".m3u8", StringComparison.OrdinalIgnoreCase));
                    return string.IsNullOrEmpty(proxied) ? m.Value : $"URI=\"{proxied}\"";
                }, RegexOptions.IgnoreCase);
                sb.Append(rewrittenTag).Append('\n');
                if (trimmed.StartsWith("#EXT-X-STREAM-INF", StringComparison.OrdinalIgnoreCase))
                    expectVariantNext = true;
                continue;
            }

            var isVar = expectVariantNext || trimmed.EndsWith(".m3u8", StringComparison.OrdinalIgnoreCase);
            expectVariantNext = false;
            sb.Append(ProxyUrlFor(trimmed, isVar)).Append('\n');
        }
        return sb.ToString();
    }

    private async Task ServeLoopAsync(Uri? sourceManifestUri, string? rawStreamUrl, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            Socket clientSocket;
            try
            {
                clientSocket = await _listener.AcceptSocketAsync(ct).ConfigureAwait(false);
            }
            catch
            {
                break;
            }
            _ = Task.Run(() => HandleClientSocketAsync(clientSocket, sourceManifestUri, rawStreamUrl, ct), CancellationToken.None);
        }
    }

    private bool IsValidSessionToken(string? providedToken)
    {
        if (string.IsNullOrEmpty(providedToken) || providedToken.Length != SessionToken.Length)
            return false;
        return CryptographicOperations.FixedTimeEquals(
            Encoding.ASCII.GetBytes(providedToken),
            Encoding.ASCII.GetBytes(SessionToken));
    }

    private async Task HandleClientSocketAsync(Socket socket, Uri? sourceManifestUri, string? rawStreamUrl, CancellationToken ct)
    {
        using (socket)
        {
            socket.NoDelay = true;
            await using var stream = NetworkGuard.WrapNetworkStream(socket, ownsSocket: false);
            try
            {
                var (reqTarget, reqHost) = await ReadHttpRequestTargetAndHostAsync(stream, ct).ConfigureAwait(false);
                if (reqTarget is null) return;

                // m8-3: Strictly require Host header to match 127.0.0.1:<Port> (blocks DNS rebinding / foreign Host headers)
                var expectedHost = $"127.0.0.1:{LocalRootUri.Port.ToString(CultureInfo.InvariantCulture)}";
                if (!string.Equals(reqHost, expectedHost, StringComparison.Ordinal))
                {
                    await WriteHttpStatusAsync(stream, 403, "Forbidden", ct).ConfigureAwait(false);
                    return;
                }

                if (!Uri.TryCreate(LocalRootUri, reqTarget, out var reqUri))
                {
                    await WriteHttpStatusAsync(stream, 400, "Bad Request", ct).ConfigureAwait(false);
                    return;
                }

                var path = reqUri.AbsolutePath;
                var allow = _allowInternet();

                string? providedToken = null;
                string? resourceId = null;

                // Support only opaque path /s/<token>/<id> (Bloccante 2 + m8-3; legacy /proxy?u= removed)
                if (path.StartsWith("/s/", StringComparison.Ordinal))
                {
                    var rest = path[3..];
                    var slash = rest.IndexOf('/');
                    if (slash > 0 && slash < rest.Length - 1)
                    {
                        providedToken = rest[..slash];
                        resourceId = rest[(slash + 1)..];
                    }
                }

                // Minore 2 + m8-3: Require valid session token and non-empty resourceId on every request
                if (!IsValidSessionToken(providedToken) || string.IsNullOrEmpty(resourceId))
                {
                    await WriteHttpStatusAsync(stream, 403, "Forbidden", ct).ConfigureAwait(false);
                    return;
                }

                if (resourceId == "stream.mp3" && rawStreamUrl is not null)
                {
                    using var live = await NetworkGuard.OpenVerifiedStreamAsync(rawStreamUrl, allow, client: _http, ct: ct).ConfigureAwait(false);
                    var contentType = live.Response.Content.Headers.ContentType?.ToString() ?? "audio/mpeg";
                    var hdr = Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nContent-Type: {contentType}\r\nConnection: close\r\n\r\n");
                    await stream.WriteAsync(hdr, ct).ConfigureAwait(false);
                    await live.Stream.CopyToAsync(stream, ct).ConfigureAwait(false);
                    await stream.FlushAsync(ct).ConfigureAwait(false);
                    return;
                }

                Uri? targetUri;
                lock (_graphLock)
                    _idToUrl.TryGetValue(resourceId, out targetUri);

                // Minore 2: Any unknown <id> or URL outside the validated manifest graph returns 403 Forbidden
                if (targetUri is null)
                {
                    await WriteHttpStatusAsync(stream, 403, "Forbidden", ct).ConfigureAwait(false);
                    return;
                }

                bool allowedInGraph;
                lock (_graphLock)
                    allowedInGraph = _allowedGraphUrls.Contains(targetUri.AbsoluteUri);
                if (!allowedInGraph)
                {
                    await WriteHttpStatusAsync(stream, 403, "Forbidden", ct).ConfigureAwait(false);
                    return;
                }

                using var upstream = await HlsPlaylist.SendFollowingValidatedRedirectsAsync(_http, targetUri, allow, checkDns: true, ct).ConfigureAwait(false);
                if (upstream is null || !upstream.IsSuccessStatusCode)
                {
                    await WriteHttpStatusAsync(stream, 502, "Bad Gateway", ct).ConfigureAwait(false);
                    return;
                }

                var finalUri = upstream.RequestMessage?.RequestUri ?? targetUri;
                var mediaType = upstream.Content.Headers.ContentType?.MediaType;
                if (HlsPlaylist.IsHlsUrl(finalUri) || HlsPlaylist.IsHlsContentType(mediaType))
                {
                    var text = await upstream.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                    foreach (var item in HlsPlaylist.ExtractManifestReferences(text))
                    {
                        if (!Uri.TryCreate(finalUri, item.RawUri, out var refUri)
                            || refUri.Scheme is not ("http" or "https")
                            || !string.IsNullOrEmpty(refUri.UserInfo))
                        {
                            await WriteHttpStatusAsync(stream, 403, "Forbidden", ct).ConfigureAwait(false);
                            return;
                        }
                        await NetworkGuard.ResolveAddressesAsync(refUri.OriginalString, allow, ct: ct).ConfigureAwait(false);
                    }
                    var rewritten = RewriteManifestToOpaquePaths(text, finalUri);
                    var bytes = Encoding.UTF8.GetBytes(rewritten);
                    await WriteHttpResponseAsync(stream, 200, "OK", "application/vnd.apple.mpegurl", bytes, ct).ConfigureAwait(false);
                    return;
                }

                var segBytes = await upstream.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
                await WriteHttpResponseAsync(stream, 200, "OK", mediaType ?? "video/mp2t", segBytes, ct).ConfigureAwait(false);
            }
            catch
            {
                try { await WriteHttpStatusAsync(stream, 403, "Forbidden", ct).ConfigureAwait(false); } catch { }
            }
        }
    }

    private static async Task<(string? Target, string? Host)> ReadHttpRequestTargetAndHostAsync(Stream stream, CancellationToken ct)
    {
        using var ms = new MemoryStream();
        var one = new byte[1];
        uint tail = 0;
        while (ms.Length < 16 * 1024)
        {
            var n = await stream.ReadAsync(one.AsMemory(0, 1), ct).ConfigureAwait(false);
            if (n <= 0) break;
            ms.WriteByte(one[0]);
            tail = (tail << 8) | one[0];
            if (tail == 0x0D0A0D0Au) break;
        }
        if (ms.Length == 0) return (null, null);
        var text = Encoding.ASCII.GetString(ms.GetBuffer(), 0, (int)ms.Length);
        var lines = text.Split(["\r\n"], StringSplitOptions.RemoveEmptyEntries);
        if (lines.Length == 0) return (null, null);
        var parts = lines[0].Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var target = parts.Length >= 2 ? parts[1] : null;
        string? host = null;
        for (var i = 1; i < lines.Length; i++)
        {
            var line = lines[i];
            if (line.StartsWith("Host:", StringComparison.OrdinalIgnoreCase))
            {
                host = line[5..].Trim();
                break;
            }
        }
        return (target, host);
    }

    private static Task WriteHttpStatusAsync(Stream stream, int code, string reason, CancellationToken ct) =>
        WriteHttpResponseAsync(stream, code, reason, "text/plain", [], ct);

    private static async Task WriteHttpResponseAsync(Stream stream, int code, string reason, string contentType, byte[] body, CancellationToken ct)
    {
        var hdr = Encoding.ASCII.GetBytes(
            $"HTTP/1.1 {code.ToString(CultureInfo.InvariantCulture)} {reason}\r\nContent-Type: {contentType}\r\nContent-Length: {body.Length.ToString(CultureInfo.InvariantCulture)}\r\nConnection: close\r\n\r\n");
        await stream.WriteAsync(hdr, ct).ConfigureAwait(false);
        if (body.Length > 0)
            await stream.WriteAsync(body, ct).ConfigureAwait(false);
        await stream.FlushAsync(ct).ConfigureAwait(false);
    }

    public void Dispose()
    {
        try { _stop.Cancel(); } catch { }
        try { _listener.Stop(); } catch { }
        try { _ownedHttp?.Dispose(); } catch { }
        try { _stop.Dispose(); } catch { }
    }
}

#if WINDOWS
internal static class HlsPlayer
{
    public static Handle Open(Uri uri, string? deviceId, int volume, Action onStopped, ILogger? log = null, Func<bool>? allowInternet = null)
    {
        using var openCts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var proxy = HlsLoopbackProxy.StartForHlsAsync(
            uri,
            allowInternet ?? (() => NetworkGuard.IsInternetAllowed(null)),
            ct: openCts.Token).GetAwaiter().GetResult();

        AdaptiveMediaSource? adaptive = null;
        MediaSource? mediaSource = null;
        MediaPlayer? player = null;
        try
        {
            // AdaptiveMediaSource receives ONLY the local 127.0.0.1 loopback proxy URI, never a remote or LAN URL (B2).
            var created = AdaptiveMediaSource.CreateFromUriAsync(proxy.LocalManifestUri).AsTask(openCts.Token).GetAwaiter().GetResult();
            if (created.Status != AdaptiveMediaSourceCreationStatus.Success || created.MediaSource is null)
                throw new InvalidOperationException($"HLS adaptive source failed ({created.Status})");

            adaptive = created.MediaSource;
            mediaSource = MediaSource.CreateFromAdaptiveMediaSource(adaptive);
            player = new MediaPlayer
            {
                AudioCategory = MediaPlayerAudioCategory.Media,
                Volume = Math.Clamp(volume, 0, 100) / 100.0,
            };
            player.CommandManager.IsEnabled = false;
            if (!string.IsNullOrWhiteSpace(deviceId))
            {
                try
                {
                    using var devCts = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                    var renders = DeviceInformation.FindAllAsync(MediaDevice.GetAudioRenderSelector())
                        .AsTask(devCts.Token).GetAwaiter().GetResult();
                    var dev = renders.FirstOrDefault(d => HlsPlaylist.MatchesAudioRenderDevice(d.Id, deviceId));
                    if (dev is not null) player.AudioDevice = dev;
                    else log?.LogWarning("HLS output device {DeviceId} was not found among active render endpoints; using default output", deviceId);
                }
                catch (Exception ex)
                {
                    log?.LogWarning(ex, "Failed to select HLS output device {DeviceId}; using default output", deviceId);
                }
            }
            var handle = new Handle(player, mediaSource, adaptive, proxy, onStopped);
            player.MediaEnded += (_, _) => handle.NotifyStopped();
            player.MediaFailed += (_, args) =>
            {
                log?.LogDebug("HLS playback failed ({Error}): {Message}", args.Error, args.ErrorMessage);
                handle.NotifyStopped();
            };
            player.Source = mediaSource;
            player.Play();
            return handle;
        }
        catch
        {
            player?.Dispose();
            mediaSource?.Dispose();
            adaptive?.Dispose();
            proxy.Dispose();
            throw;
        }
    }

    internal sealed class Handle(MediaPlayer player, MediaSource source, AdaptiveMediaSource adaptive, HlsLoopbackProxy proxy, Action onStopped) : IDisposable
    {
        private int _stopped;
        private int _disposed;

        public bool IsStopped => Volatile.Read(ref _stopped) != 0;

        public void NotifyStopped()
        {
            if (Interlocked.Exchange(ref _stopped, 1) != 0) return;
            if (Volatile.Read(ref _disposed) != 0) return;
            _ = Task.Run(onStopped);
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
            Interlocked.Exchange(ref _stopped, 1);
            try { player.Pause(); } catch { }
            try { player.Source = null; } catch { }
            try { player.Dispose(); } catch { }
            try { source.Dispose(); } catch { }
            try { adaptive.Dispose(); } catch { }
            try { proxy.Dispose(); } catch { }
        }
    }
}
#endif
