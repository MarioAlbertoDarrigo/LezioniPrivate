using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace PhoneBox.Agent;

/// <summary>
/// Centralized network guard, DNS verifier, and socket/HTTP factory for the fork's Offline-First policy
/// (<see cref="AgentConfig.EnableOptionalInternetFeatures"/>):
/// <list type="bullet">
/// <item>When <see cref="AgentConfig.EnableOptionalInternetFeatures"/> is <c>false</c> (the default), all outbound
/// requests to public Internet domains are blocked before any DNS lookup (<c>0</c> DNS queries).</item>
/// <item>For configurable LAN services, hostname shape alone (<c>.lan</c>, <c>.local</c>, single-label) is never
/// sufficient: all resolved IP addresses from DNS must be strictly private/loopback/link-local/ULA
/// (<c>127.0.0.0/8</c>, <c>::1</c>, <c>10.0.0.0/8</c>, <c>172.16.0.0/12</c>, <c>192.168.0.0/16</c>,
/// <c>169.254.0.0/16</c>, <c>fe80::/10</c>, <c>fc00::/7</c>). If even a single resolved IP is public, CGNAT
/// (<c>100.64.0.0/10</c>), unspecified, broadcast, multicast, or NAT64/6to4/Teredo, the connection is blocked before
/// any socket is opened.</item>
/// <item>All sockets connect directly to the verified <see cref="IPAddress"/> (<see cref="IPEndPoint"/>), never passing
/// a hostname to <see cref="Socket.ConnectAsync(string, int, CancellationToken)"/> (preventing OS-level DNS rebinding).</item>
/// <item>All HTTP handlers set <see cref="SocketsHttpHandler.AllowAutoRedirect"/> to <c>false</c>; any redirect must be
/// re-validated at every hop.</item>
/// </list>
/// </summary>
public static class NetworkGuard
{
    public class NotLocalException(string message = "not a local address") : IOException(message);

    private static readonly string[] LocalSuffixes =
    [
        ".localhost",
        ".local",
        ".lan",
        ".home.arpa",
        ".internal",
    ];

    private static readonly string[] WildcardDnsSuffixes =
    [
        ".nip.io",
        ".sslip.io",
        ".xip.io",
        ".traefik.me",
        ".localtest.me",
        ".lvh.me",
    ];

    private static readonly AsyncLocal<Func<string, CancellationToken, Task<IPAddress[]>>?> ScopedResolver = new();
    private static readonly AsyncLocal<Action<string>?> ScopedOnDnsQuery = new();
    private static readonly AsyncLocal<Action<IPEndPoint>?> ScopedOnSocketConnect = new();
    private static readonly AsyncLocal<Func<bool>?> ScopedAllowInternet = new();

    /// <summary>Default OS DNS resolver.</summary>
    public static Task<IPAddress[]> DefaultDnsResolveAsync(string host, CancellationToken ct) =>
        Dns.GetHostAddressesAsync(host, ct);

    /// <summary>Default OS reverse-DNS lookup (used only when internet features are enabled).</summary>
    public static Task<IPHostEntry> DefaultDnsGetHostEntryAsync(string hostOrIp, CancellationToken ct = default) =>
        Dns.GetHostEntryAsync(hostOrIp, ct);

    /// <summary>The active DNS resolver for the current async flow (or <see cref="DefaultDnsResolveAsync"/>).</summary>
    public static Func<string, CancellationToken, Task<IPAddress[]>> CurrentResolver =>
        ScopedResolver.Value ?? DefaultDnsResolveAsync;

    internal static bool HasTestResolver => ScopedResolver.Value is not null;

    /// <summary>Runs <paramref name="action"/> with a scoped DNS resolver and optional DNS/socket observation callbacks (for tests).</summary>
    public static async Task WithTestHooksAsync(
        Func<string, CancellationToken, Task<IPAddress[]>>? resolver,
        Action<string>? onDnsQuery,
        Action<IPEndPoint>? onSocketConnect,
        Func<Task> action,
        Func<bool>? allowInternetOverride = null)
    {
        var prevResolver = ScopedResolver.Value;
        var prevDns = ScopedOnDnsQuery.Value;
        var prevSocket = ScopedOnSocketConnect.Value;
        var prevInternet = ScopedAllowInternet.Value;
        ScopedResolver.Value = resolver;
        ScopedOnDnsQuery.Value = onDnsQuery;
        ScopedOnSocketConnect.Value = onSocketConnect;
        ScopedAllowInternet.Value = allowInternetOverride;
        try
        {
            await action();
        }
        finally
        {
            ScopedResolver.Value = prevResolver;
            ScopedOnDnsQuery.Value = prevDns;
            ScopedOnSocketConnect.Value = prevSocket;
            ScopedAllowInternet.Value = prevInternet;
        }
    }

    internal static void RecordSocketConnect(IPEndPoint ep) => ScopedOnSocketConnect.Value?.Invoke(ep);

    /// <summary>True when optional internet features are enabled in <paramref name="config"/>.</summary>
    public static bool IsInternetAllowed(AgentConfig? config) =>
        ScopedAllowInternet.Value?.Invoke() ?? (config?.EnableOptionalInternetFeatures == true);

    /// <summary>
    /// Fast syntactic pre-check (0 DNS queries): true when <paramref name="hostOrUrl"/> is a candidate for connection
    /// under <paramref name="config"/>. Note: for hostnames when Internet is OFF, actual connection still requires
    /// <see cref="ResolveAddressesAsync"/> to verify that all resolved IPs are strictly private/LAN.
    /// </summary>
    public static bool IsAllowed(AgentConfig? config, string? hostOrUrl)
    {
        if (string.IsNullOrWhiteSpace(hostOrUrl)) return false;
        var host = ExtractHost(hostOrUrl);
        if (string.IsNullOrEmpty(host)) return false;
        if (TryParseCanonicalIp(host, out var ip, out var isAmbiguous))
        {
            var normalizedIp = ip!.IsIPv4MappedToIPv6 ? ip.MapToIPv4() : ip;
            if (IsPrivateOrLanIp(normalizedIp)) return true;
            return IsInternetAllowed(config) && IsRoutablePublicIp(normalizedIp);
        }
        if (isAmbiguous) return false;
        if (IsPrivateOrLanHost(host)) return true;
        var normalized = host.TrimEnd('.');
        if (normalized.Length is 0 or > 253 || !IsValidHostname(normalized)) return false;
        if (normalized.Equals("invalid", StringComparison.OrdinalIgnoreCase)
            || normalized.EndsWith(".invalid", StringComparison.OrdinalIgnoreCase)) return false;
        foreach (var wildcard in WildcardDnsSuffixes)
        {
            if (normalized.EndsWith(wildcard, StringComparison.OrdinalIgnoreCase)
                || normalized.Equals(wildcard[1..], StringComparison.OrdinalIgnoreCase))
                return false;
        }
        return IsInternetAllowed(config);
    }

    /// <summary>Fast syntactic pre-check for <paramref name="uri"/>.</summary>
    public static bool IsAllowed(AgentConfig? config, Uri? uri)
    {
        if (uri is null) return false;
        if (uri.IsFile) return true;
        if (uri.Scheme is not ("http" or "https" or "ws" or "wss")) return false;
        if (!string.IsNullOrEmpty(uri.UserInfo)) return false;
        return IsAllowed(config, uri.OriginalString);
    }

    /// <summary>
    /// Full asynchronous check including controlled DNS resolution and verification that ALL resolved IPs are allowed.
    /// </summary>
    public static async Task<bool> CanConnectAsync(
        AgentConfig? config,
        string? hostOrUrl,
        CancellationToken ct = default,
        Func<string, CancellationToken, Task<IPAddress[]>>? resolve = null)
    {
        try
        {
            var allowInternet = IsInternetAllowed(config);
            if (!IsAllowed(config, hostOrUrl))
                return false;
            if (!allowInternet || resolve is not null || ScopedResolver.Value is not null)
            {
                var ips = await ResolveAddressesAsync(hostOrUrl, allowInternet, resolve, ct);
                return ips.Length > 0;
            }
            return true;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Syntactic check (without DNS) for whether <paramref name="hostOrUrl"/> is a canonical private/LAN IP literal
    /// or a local/mDNS candidate hostname (<c>localhost</c>, <c>.local</c>, <c>.lan</c>, <c>.home.arpa</c>,
    /// <c>.internal</c>, or single-label hostname). Rejects all ambiguous IP forms (integer, octal, hex, shorthand).
    /// </summary>
    public static bool IsPrivateOrLanHost(string? hostOrUrl)
    {
        var host = ExtractHost(hostOrUrl);
        if (string.IsNullOrEmpty(host)) return false;

        if (TryParseCanonicalIp(host, out var ip, out var isAmbiguous))
            return IsPrivateOrLanIp(ip!);
        if (isAmbiguous) return false;

        return IsLanCandidateHostname(host);
    }

    /// <summary>
    /// Strictly parses canonical IPv4 (<c>a.b.c.d</c> decimal with 4 parts and no leading zeros) or canonical IPv6
    /// literals. Flags any alternative numeric/hex/octal/shorthand IP notation (e.g. <c>2130706433</c>,
    /// <c>0177.0.0.1</c>, <c>0x7f.0.0.1</c>, <c>127.1</c>, <c>192.168.1</c>) as <paramref name="isAmbiguousIpLiteral"/>.
    /// </summary>
    public static bool TryParseCanonicalIp(string? rawHost, out IPAddress? ip, out bool isAmbiguousIpLiteral)
    {
        ip = null;
        isAmbiguousIpLiteral = false;
        if (string.IsNullOrWhiteSpace(rawHost)) return false;
        var host = rawHost.Trim();
        if (host.StartsWith('[') && host.EndsWith(']') && host.Length > 2)
            host = host[1..^1];

        if (host.Contains(':', StringComparison.Ordinal))
        {
            if (IPAddress.TryParse(host, out var parsedV6) && parsedV6.AddressFamily == AddressFamily.InterNetworkV6)
            {
                ip = parsedV6;
                return true;
            }
            isAmbiguousIpLiteral = true;
            return false;
        }

        // Check for dotted or single-token numeric/hex forms (IPv4 canonical vs alternative forms)
        var parts = host.Split('.');
        var allNumericOrHex = parts.All(IsNumericOrHexToken);
        if (parts.Length == 4 && parts.All(IsCanonicalIpv4Octet))
        {
            if (IPAddress.TryParse(host, out var parsedV4)
                && parsedV4.AddressFamily == AddressFamily.InterNetwork
                && string.Equals(parsedV4.ToString(), host, StringComparison.Ordinal))
            {
                ip = parsedV4;
                return true;
            }
            isAmbiguousIpLiteral = true;
            return false;
        }

        if (allNumericOrHex || IPAddress.TryParse(host, out _))
        {
            isAmbiguousIpLiteral = true;
            return false;
        }

        return false;
    }

    private static bool IsCanonicalIpv4Octet(string part)
    {
        if (part.Length is 0 or > 3) return false;
        if (part.Length > 1 && part[0] == '0') return false; // reject octal / leading zeros like "01" or "0177"
        var val = 0;
        foreach (var ch in part)
        {
            if (ch is < '0' or > '9') return false;
            val = val * 10 + (ch - '0');
        }
        return val <= 255;
    }

    private static bool IsNumericOrHexToken(string part)
    {
        if (string.IsNullOrEmpty(part)) return false;
        if (part.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
            return part.Length > 2 && part[2..].All(Uri.IsHexDigit);
        return part.All(char.IsAsciiDigit);
    }

    /// <summary>
    /// True when <paramref name="ip"/> is strictly loopback (<c>127.0.0.0/8</c>, <c>::1</c>), RFC 1918 private
    /// (<c>10.0.0.0/8</c>, <c>172.16.0.0/12</c>, <c>192.168.0.0/16</c>), link-local (<c>169.254.0.0/16</c>,
    /// <c>fe80::/10</c>), or IPv6 Unique Local (<c>fc00::/7</c>).
    /// Explicitly rejects <c>0.0.0.0/8</c>, <c>::</c>, <c>255.255.255.255</c>, multicast (<c>224.0.0.0/4</c>,
    /// <c>ff00::/8</c>), CGNAT / Tailscale (<c>100.64.0.0/10</c>), NAT64 (<c>64:ff9b::/96</c>), 6to4 (<c>2002::/16</c>),
    /// Teredo (<c>2001::/32</c>), and IPv4-mapped public/reserved IPv6 addresses.
    /// </summary>
    public static bool IsPrivateOrLanIp(IPAddress? ip)
    {
        if (ip is null) return false;
        if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();

        if (ip.Equals(IPAddress.Any) || ip.Equals(IPAddress.Broadcast) || ip.Equals(IPAddress.IPv6Any))
            return false;

        if (ip.AddressFamily == AddressFamily.InterNetwork)
        {
            var b = ip.GetAddressBytes();
            if (b[0] == 0 || b[0] >= 224) return false; // 0.0.0.0/8, multicast 224/4, reserved/broadcast 240/4
            if (b[0] == 100 && (b[1] & 0xC0) == 64) return false; // 100.64.0.0/10 CGNAT / Tailscale is NOT treated as LAN
            return b[0] == 127
                || b[0] == 10
                || (b[0] == 172 && b[1] is >= 16 and <= 31)
                || (b[0] == 192 && b[1] == 168)
                || (b[0] == 169 && b[1] == 254);
        }

        if (ip.AddressFamily == AddressFamily.InterNetworkV6)
        {
            if (ip.IsIPv6Multicast || ip.IsIPv6Teredo || ip.IsIPv6SiteLocal) return false;
            var b = ip.GetAddressBytes();
            // Reject NAT64 (64:ff9b::/96 and 64:ff9b:1::/48)
            if (b[0] == 0x00 && b[1] == 0x64 && b[2] == 0xff && b[3] == 0x9b) return false;
            // Reject 6to4 (2002::/16)
            if (b[0] == 0x20 && b[1] == 0x02) return false;
            // Reject Teredo (2001:0000::/32) and documentation (2001:0db8::/32, 3fff::/20)
            if (b[0] == 0x20 && b[1] == 0x01 && ((b[2] == 0x00 && b[3] == 0x00) || (b[2] == 0x0d && b[3] == 0xb8))) return false;
            if (b[0] == 0x3f && b[1] == 0xff && (b[2] & 0xf0) == 0) return false;
            // In ::/96 (first 12 bytes 0), only ::1 (IPv6Loopback) is valid; reject :: and IPv4-compatible ::a.b.c.d
            if (b.Take(12).All(x => x == 0))
                return IPAddress.IsLoopback(ip);
            if (IPAddress.IsLoopback(ip)) return true;
            // Link-local fe80::/10
            if (b[0] == 0xfe && (b[1] & 0xc0) == 0x80) return true;
            // Unique Local fc00::/7 (fc00::..fdff::)
            if ((b[0] & 0xfe) == 0xfc) return true;
        }

        return false;
    }

    /// <summary>True when <paramref name="ip"/> is a routable unicast public IP address (not unspecified, broadcast, multicast, or special-use).</summary>
    public static bool IsRoutablePublicIp(IPAddress? ip)
    {
        if (ip is null) return false;
        if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
        return WidgetFeedProxy.IsPublicAddress(ip);
    }

    /// <summary>
    /// Resolves <paramref name="hostOrUrl"/> and verifies every returned IP against the current policy:
    /// <list type="bullet">
    /// <item>Rejects ambiguous IP literals before any DNS lookup.</item>
    /// <item>When <paramref name="allowInternet"/> is <c>false</c>, rejects non-LAN domain names before any DNS lookup
    /// (<c>0</c> DNS queries), resolves LAN candidate names via <paramref name="resolve"/> (or <see cref="CurrentResolver"/>),
    /// and requires at least one resolved IP and that <b>ALL</b> resolved IPs satisfy <see cref="IsPrivateOrLanIp"/>.</item>
    /// </list>
    /// </summary>
    public static async Task<IPAddress[]> ResolveAddressesAsync(
        string? hostOrUrl,
        bool allowInternet,
        Func<string, CancellationToken, Task<IPAddress[]>>? resolve = null,
        CancellationToken ct = default)
    {
        if (ScopedAllowInternet.Value is { } overrideAllow)
            allowInternet = overrideAllow();

        var host = ExtractHost(hostOrUrl);
        if (string.IsNullOrEmpty(host))
            throw new NotLocalException("empty host");

        if (TryParseCanonicalIp(host, out var literalIp, out var isAmbiguous))
        {
            var normalizedIp = literalIp!.IsIPv4MappedToIPv6 ? literalIp.MapToIPv4() : literalIp;
            if (IsPrivateOrLanIp(normalizedIp))
                return [normalizedIp];
            if (allowInternet && IsRoutablePublicIp(normalizedIp))
                return [normalizedIp];
            throw new NotLocalException("disallowed IP address");
        }

        if (isAmbiguous)
            throw new NotLocalException("ambiguous IP literal");

        var normalizedHost = host.TrimEnd('.');
        if (normalizedHost.Length is 0 or > 253)
            throw new NotLocalException("invalid hostname");

        // RFC 6761 §6.4: .invalid is always non-existent
        if (normalizedHost.Equals("invalid", StringComparison.OrdinalIgnoreCase)
            || normalizedHost.EndsWith(".invalid", StringComparison.OrdinalIgnoreCase))
            throw new SocketException((int)SocketError.HostNotFound);

        foreach (var wildcard in WildcardDnsSuffixes)
        {
            if (normalizedHost.EndsWith(wildcard, StringComparison.OrdinalIgnoreCase)
                || normalizedHost.Equals(wildcard[1..], StringComparison.OrdinalIgnoreCase))
                throw new NotLocalException("wildcard DNS host");
        }

        if (!IsValidHostname(normalizedHost))
            throw new NotLocalException("invalid hostname");

        if (!allowInternet && !IsLanCandidateHostname(normalizedHost))
            throw new NotLocalException("public host blocked while internet features are disabled");

        var resolver = resolve ?? CurrentResolver;
        ScopedOnDnsQuery.Value?.Invoke(normalizedHost);
        IPAddress[] resolved;
        try
        {
            resolved = await resolver(normalizedHost, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (SocketException)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw new SocketException((int)SocketError.HostNotFound, ex.Message);
        }

        if (resolved is null || resolved.Length == 0)
            throw new SocketException((int)SocketError.HostNotFound);

        var normalized = new IPAddress[resolved.Length];
        for (var i = 0; i < resolved.Length; i++)
        {
            var a = resolved[i];
            normalized[i] = a.IsIPv4MappedToIPv6 ? a.MapToIPv4() : a;
        }

        if (!allowInternet)
        {
            if (normalized.Any(a => !IsPrivateOrLanIp(a)))
                throw new NotLocalException("DNS resolved to a non-LAN IP address");
        }
        else
        {
            if (normalized.Any(a => !IsPrivateOrLanIp(a) && !IsRoutablePublicIp(a)))
                throw new NotLocalException("DNS resolved to a reserved or unroutable IP address");
        }

        return normalized;
    }

    /// <summary>
    /// Resolves <paramref name="host"/> via <see cref="ResolveAddressesAsync"/> and opens a TCP <see cref="Socket"/>
    /// connected directly to the verified <see cref="IPAddress"/> (<see cref="IPEndPoint"/>), preventing DNS rebinding.
    /// </summary>
    public static async Task<Socket> ConnectSocketAsync(
        string host,
        int port,
        bool allowInternet,
        Func<string, CancellationToken, Task<IPAddress[]>>? resolve = null,
        CancellationToken ct = default)
    {
        var addresses = await ResolveAddressesAsync(host, allowInternet, resolve, ct);
        for (var i = 0; ; i++)
        {
            var ip = addresses[i];
            var ep = new IPEndPoint(ip, port);
            var socket = new Socket(ip.AddressFamily, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
            try
            {
                ScopedOnSocketConnect.Value?.Invoke(ep);
                await socket.ConnectAsync(ep, ct);
                return socket;
            }
            catch (SocketException) when (i < addresses.Length - 1)
            {
                socket.Dispose();
            }
            catch
            {
                socket.Dispose();
                throw;
            }
        }
    }

    /// <summary>
    /// Creates a hardened <see cref="SocketsHttpHandler"/> with <c>AllowAutoRedirect = false</c> and a
    /// <c>ConnectCallback</c> that resolves and verifies all IPs through <see cref="ConnectSocketAsync"/> and connects
    /// directly to the verified <see cref="IPAddress"/>.
    /// </summary>
    public static SocketsHttpHandler CreateHttpHandler(
        Func<bool>? allowInternet = null,
        Func<string, CancellationToken, Task<IPAddress[]>>? resolve = null,
        TimeSpan? connectTimeout = null,
        TimeSpan? pooledLifetime = null,
        RemoteCertificateValidationCallback? certificateCallback = null)
    {
        var handler = new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false,
            UseProxy = false,
            AutomaticDecompression = DecompressionMethods.All,
            ConnectTimeout = connectTimeout ?? TimeSpan.FromSeconds(10),
            PooledConnectionLifetime = pooledLifetime ?? TimeSpan.FromMinutes(5),
            ConnectCallback = async (ctx, token) =>
            {
                if (ctx.InitialRequestMessage?.RequestUri?.OriginalString is { } orig)
                {
                    var origHost = ExtractHost(orig);
                    if (!string.IsNullOrEmpty(origHost))
                    {
                        TryParseCanonicalIp(origHost, out _, out var origAmbiguous);
                        if (origAmbiguous)
                            throw new NotLocalException("ambiguous IP literal in request URI");
                    }
                }
                var allow = allowInternet?.Invoke() ?? false;
                var socket = await ConnectSocketAsync(ctx.DnsEndPoint.Host, ctx.DnsEndPoint.Port, allow, resolve, token);
                return new NetworkStream(socket, ownsSocket: true);
            },
        };
        if (certificateCallback is not null)
        {
            handler.SslOptions = new SslClientAuthenticationOptions
            {
                RemoteCertificateValidationCallback = certificateCallback,
            };
        }
        return handler;
    }

    /// <summary>Creates an <see cref="HttpClient"/> backed by <see cref="CreateHttpHandler"/>.</summary>
    public static HttpClient CreateHttpClient(
        Func<bool>? allowInternet = null,
        Func<string, CancellationToken, Task<IPAddress[]>>? resolve = null,
        TimeSpan? timeout = null,
        TimeSpan? connectTimeout = null,
        long? maxResponseBufferBytes = null,
        RemoteCertificateValidationCallback? certificateCallback = null)
    {
        var handler = CreateHttpHandler(allowInternet, resolve, connectTimeout, certificateCallback: certificateCallback);
        return WrapHttpClient(handler, timeout ?? TimeSpan.FromSeconds(15), maxResponseBufferBytes, disposeHandler: true);
    }

    /// <summary>Wraps a pre-created <see cref="HttpMessageHandler"/> in an <see cref="HttpClient"/>.</summary>
    public static HttpClient WrapHttpClient(
        HttpMessageHandler handler,
        TimeSpan? timeout = null,
        long? maxResponseBufferBytes = null,
        bool disposeHandler = true)
    {
        var client = new HttpClient(handler, disposeHandler)
        {
            Timeout = timeout ?? TimeSpan.FromSeconds(15),
        };
        if (maxResponseBufferBytes is { } max)
            client.MaxResponseContentBufferSize = max;
        return client;
    }

    /// <summary>Creates a custom <see cref="SocketsHttpHandler"/> with <c>AllowAutoRedirect = false</c> and <c>UseProxy = false</c>.</summary>
    public static SocketsHttpHandler CreateCustomSocketsHttpHandler(
        Func<SocketsHttpConnectionContext, CancellationToken, ValueTask<Stream>> connectCallback,
        TimeSpan? connectTimeout = null,
        TimeSpan? pooledLifetime = null,
        DecompressionMethods decompression = DecompressionMethods.All,
        RemoteCertificateValidationCallback? certificateCallback = null)
    {
        var handler = new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false,
            UseProxy = false,
            AutomaticDecompression = decompression,
            ConnectTimeout = connectTimeout ?? TimeSpan.FromSeconds(10),
            ConnectCallback = connectCallback,
        };
        if (pooledLifetime is { } lifetime)
            handler.PooledConnectionLifetime = lifetime;
        if (certificateCallback is not null)
        {
            handler.SslOptions = new SslClientAuthenticationOptions
            {
                RemoteCertificateValidationCallback = certificateCallback,
            };
        }
        return handler;
    }

    /// <summary>Creates a raw TCP <see cref="Socket"/> for a verified endpoint.</summary>
    public static Socket CreateRawSocket(
        AddressFamily family = AddressFamily.InterNetwork,
        SocketType socketType = SocketType.Stream,
        ProtocolType protocolType = ProtocolType.Tcp,
        bool noDelay = true)
    {
        var socket = new Socket(family, socketType, protocolType);
        if (socketType == SocketType.Stream && protocolType == ProtocolType.Tcp)
            socket.NoDelay = noDelay;
        return socket;
    }

    /// <summary>Creates a local Unix domain stream <see cref="Socket"/>.</summary>
    public static Socket CreateUnixDomainSocket() =>
        new(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);

    /// <summary>Creates a <see cref="TcpClient"/>.</summary>
    public static TcpClient CreateTcpClient() => new();

    /// <summary>Creates a <see cref="System.Net.WebSockets.ClientWebSocket"/>.</summary>
    public static System.Net.WebSockets.ClientWebSocket CreateClientWebSocket() => new();

    /// <summary>Creates a local broadcast <see cref="UdpClient"/> for Wake-on-LAN.</summary>
    public static UdpClient CreateBroadcastUdpClient(IPAddress localAddress) =>
        new(new IPEndPoint(localAddress, 0)) { EnableBroadcast = true };

    /// <summary>Wraps a <see cref="Socket"/> in a <see cref="NetworkStream"/>.</summary>
    public static NetworkStream WrapNetworkStream(Socket socket, bool ownsSocket = true) =>
        new(socket, ownsSocket);

    /// <summary>Creates a <see cref="TcpListener"/> on the specified <paramref name="address"/> and <paramref name="port"/>.</summary>
    public static TcpListener CreateTcpListener(IPAddress address, int port) =>
        new(address, port);

    /// <summary>Creates a loopback <see cref="TcpListener"/> on <c>127.0.0.1</c>.</summary>
    public static TcpListener CreateLoopbackTcpListener(int port = 0) =>
        new(IPAddress.Loopback, port);

    /// <summary>
    /// Resolves <paramref name="host"/> via <see cref="ResolveAddressesAsync"/>, verifies that all resolved IPs are
    /// allowed under <paramref name="allowInternet"/>, and sends an ICMP ping solely to the verified <see cref="IPAddress"/>.
    /// </summary>
    public static async Task<double?> SendPingAsync(
        string host,
        bool allowInternet,
        int timeoutMs = 2000,
        Func<string, CancellationToken, Task<IPAddress[]>>? resolve = null,
        CancellationToken ct = default)
    {
        try
        {
            var addresses = await ResolveAddressesAsync(host, allowInternet, resolve, ct).ConfigureAwait(false);
            if (addresses.Length == 0) return null;
            RecordSocketConnect(new IPEndPoint(addresses[0], 0));
            using var ping = new Ping();
            var reply = await ping.SendPingAsync(addresses[0], timeoutMs).ConfigureAwait(false);
            return reply.Status == IPStatus.Success ? reply.RoundtripTime : null;
        }
        catch
        {
            return null;
        }
    }

    // =========================================================================
    // Guarded Media Process Launcher (B3 + B-CAM + B1)
    // =========================================================================

    private static readonly Regex AllowedLoopbackProcessUrlRegex = new(
        @"\A(?:https?|rtsp)://127\.0\.0\.1:[0-9]{1,5}(?:/[^\s]*)?\z",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>
    /// Creates a <see cref="ProcessStartInfo"/> for a media binary (<c>ffmpeg</c>, <c>ffplay</c>, <c>mpv</c>, <c>vlc</c>,
    /// <c>afplay</c>, <c>parec</c>), validating that no remote URL or non-loopback network address is passed.
    /// </summary>
    public static ProcessStartInfo CreateGuardedMediaStartInfo(string executable, IEnumerable<string>? args = null)
    {
        var psi = new ProcessStartInfo(executable)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = AppPaths.NeutralCwd,
        };
        if (args is not null)
        {
            foreach (var a in args)
                psi.ArgumentList.Add(a);
        }
        ValidateMediaProcessStartInfo(psi);
        return psi;
    }

    /// <summary>
    /// Validates and starts a media process (<c>ffmpeg</c>, <c>ffplay</c>, <c>mpv</c>, <c>vlc</c>, <c>afplay</c>, <c>parec</c>).
    /// Rejects any argument containing <c>://</c> unless it is <c>fd://0</c>, <c>http://127.0.0.1:&lt;port&gt;/...</c>,
    /// or <c>rtsp://127.0.0.1:&lt;port&gt;/...</c>.
    /// </summary>
    public static Process? StartGuardedMediaProcess(ProcessStartInfo startInfo)
    {
        ValidateMediaProcessStartInfo(startInfo);
        return Process.Start(startInfo);
    }

    public static void ValidateMediaProcessStartInfo(ProcessStartInfo startInfo)
    {
        ArgumentNullException.ThrowIfNull(startInfo);
        if (!string.IsNullOrEmpty(startInfo.Arguments))
            ValidateMediaArgumentToken(startInfo.Arguments);
        foreach (var arg in startInfo.ArgumentList)
            ValidateMediaArgumentToken(arg);
    }

    private static void ValidateMediaArgumentToken(string arg)
    {
        if (string.IsNullOrEmpty(arg)) return;
        var trimmed = arg.Trim();
        if (string.Equals(trimmed, "pipe:0", StringComparison.OrdinalIgnoreCase)
            || string.Equals(trimmed, "pipe:1", StringComparison.OrdinalIgnoreCase)
            || string.Equals(trimmed, "fd://0", StringComparison.OrdinalIgnoreCase))
            return;

        if (trimmed.Contains("://", StringComparison.Ordinal))
        {
            if (!AllowedLoopbackProcessUrlRegex.IsMatch(trimmed))
                throw new NotLocalException($"Disallowed non-loopback media process URL argument: '{trimmed}'");
        }
    }

    // =========================================================================
    // RTSP / RTSPS Validation & Loopback Relay with Anti-Redirect Inspection (B-CAM)
    // =========================================================================

    public static bool TryParseRtspTarget(
        string? rawUrl,
        out bool isTls,
        out string rawHost,
        out int port,
        out string userInfo,
        out string pathAndQuery)
    {
        isTls = false;
        rawHost = "";
        port = 554;
        userInfo = "";
        pathAndQuery = "/";
        if (string.IsNullOrWhiteSpace(rawUrl)) return false;
        var s = rawUrl.Trim();
        if (s.Any(char.IsControl)) return false;

        if (s.StartsWith("rtsps://", StringComparison.OrdinalIgnoreCase))
        {
            isTls = true;
            port = 322;
            s = "https://" + s[8..];
        }
        else if (s.StartsWith("rtsp://", StringComparison.OrdinalIgnoreCase))
        {
            isTls = false;
            port = 554;
            s = "http://" + s[7..];
        }
        else
        {
            return false;
        }

        if (!Uri.TryCreate(s, UriKind.Absolute, out var uri)) return false;
        var afterScheme = s[(s.IndexOf("://", StringComparison.Ordinal) + 3)..];
        var slashIdx = afterScheme.IndexOfAny(['/', '?', '#']);
        var authority = slashIdx >= 0 ? afterScheme[..slashIdx] : afterScheme;
        pathAndQuery = slashIdx >= 0 ? afterScheme[slashIdx..] : "/";

        var atIdx = authority.LastIndexOf('@');
        var hostPort = atIdx >= 0 ? authority[(atIdx + 1)..] : authority;
        userInfo = atIdx >= 0 ? authority[..atIdx] : "";

        rawHost = StripPortFromAuthority(hostPort);
        if (string.IsNullOrEmpty(rawHost)) return false;
        if (!uri.IsDefaultPort) port = uri.Port;
        return port is > 0 and <= 65535;
    }

    public static async Task<bool> CanConnectRtspAsync(
        AgentConfig? config,
        string? rtspUrl,
        CancellationToken ct = default,
        Func<string, CancellationToken, Task<IPAddress[]>>? resolve = null)
    {
        if (!TryParseRtspTarget(rtspUrl, out _, out var rawHost, out _, out _, out _))
            return false;
        return await CanConnectAsync(config, rawHost, ct, resolve).ConfigureAwait(false);
    }

    /// <summary>
    /// Local loopback RTSP relay on <c>127.0.0.1</c> (<c>B-CAM</c> + <c>Bloccante 1</c>):
    /// <list type="bullet">
    /// <item>Resolves and validates the camera host via <see cref="ResolveAddressesAsync"/> and opens the upstream socket
    /// directly to <c>new IPEndPoint(verifiedIp, port)</c> via <see cref="ConnectSocketAsync"/>.</item>
    /// <item>For <c>rtsps://</c> cameras/printers, terminates TLS in C# using <see cref="SslStream"/> over the verified
    /// socket so RTSP protocol inspection remains active.</item>
    /// <item>Performs RTSP Basic and Digest authentication (<c>qop=auth</c> and <c>no-qop</c>, <c>MD5</c>/<c>MD5-sess</c>
    /// and <c>SHA-256</c>/<c>SHA-256-sess</c>) directly in C# over the camera's real upstream URI; <see cref="LocalRtspUrl"/>
    /// passed to <c>ffmpeg</c> never contains credentials.</item>
    /// <item>Inspects all RTSP responses/messages from the camera and immediately aborts the connection if any
    /// <c>RTSP/1.0 3xx</c> status (<c>300</c>–<c>399</c>), <c>REDIRECT</c> command, or <c>Location:</c> redirect header is seen.</item>
    /// </list>
    /// </summary>
    public sealed class RtspLoopbackRelay : IDisposable
    {
        private readonly TcpListener _listener;
        private readonly Func<CancellationToken, Task<(Socket Socket, Stream Stream)>> _connectUpstream;
        private Stream _upstream;
        private Socket _upstreamSocket;
        private readonly string _username;
        private readonly string _password;
        private readonly string _localBaseNoUser;
        private readonly string _upstreamBaseUrl;
        private readonly string _upstreamHostOnlyBaseUrl;
        private readonly CancellationTokenSource _stop = new();
        private readonly SemaphoreSlim _upstreamWriteLock = new(1, 1);
        private readonly Task _relayTask;
        private volatile bool _redirectBlocked;
        private volatile RtspAuthChallenge? _authChallenge;
        private volatile RtspPendingRequest? _lastClientRequest;
        private int _digestNc;

        public int LocalPort { get; }
        public string LocalRtspUrl { get; }
        public string UpstreamBaseUrl => _upstreamBaseUrl;
        public bool RedirectBlocked => _redirectBlocked;

        internal sealed record RtspAuthChallenge(
            bool IsDigest,
            string Realm,
            string Nonce,
            string? Opaque,
            string? AlgorithmRaw,
            bool QopAuth);

        private sealed record RtspPendingRequest(
            string Method,
            string UpstreamUri,
            string HeaderLinesWithoutAuth,
            byte[] Body,
            bool Retried401);

        private RtspLoopbackRelay(
            TcpListener listener,
            int localPort,
            Socket upstreamSocket,
            Stream upstream,
            Func<CancellationToken, Task<(Socket Socket, Stream Stream)>> connectUpstream,
            string username,
            string password,
            string localRtspUrl,
            string localBaseNoUser,
            string upstreamBaseUrl,
            string upstreamHostOnlyBaseUrl)
        {
            _listener = listener;
            LocalPort = localPort;
            _upstreamSocket = upstreamSocket;
            _upstream = upstream;
            _connectUpstream = connectUpstream;
            _username = username;
            _password = password;
            LocalRtspUrl = localRtspUrl;
            _localBaseNoUser = localBaseNoUser;
            _upstreamBaseUrl = upstreamBaseUrl;
            _upstreamHostOnlyBaseUrl = upstreamHostOnlyBaseUrl;
            _relayTask = Task.Run(() => RunRelayAsync(_stop.Token));
        }

        public static async Task<RtspLoopbackRelay> StartAsync(
            string remoteRtspUrl,
            bool allowInternet,
            bool skipTlsVerify = false,
            Func<string, CancellationToken, Task<IPAddress[]>>? resolve = null,
            CancellationToken ct = default)
        {
            if (!TryParseRtspTarget(remoteRtspUrl, out var isTls, out var rawHost, out var remotePort, out var userInfo, out var pathAndQuery))
                throw new NotLocalException("Invalid RTSP/RTSPS URL");

            var username = "";
            var password = "";
            if (!string.IsNullOrEmpty(userInfo))
            {
                var colon = userInfo.IndexOf(':');
                username = Uri.UnescapeDataString(colon >= 0 ? userInfo[..colon] : userInfo);
                password = colon >= 0 ? Uri.UnescapeDataString(userInfo[(colon + 1)..]) : "";
            }

            async Task<(Socket Socket, Stream Stream)> OpenUpstreamAsync(CancellationToken token)
            {
                using var connectCts = CancellationTokenSource.CreateLinkedTokenSource(token);
                connectCts.CancelAfter(TimeSpan.FromSeconds(6));
                var sock = await ConnectSocketAsync(rawHost, remotePort, allowInternet, resolve, connectCts.Token).ConfigureAwait(false);
                Stream stream = new NetworkStream(sock, ownsSocket: true);
                try
                {
                    if (isTls)
                    {
                        var ssl = new SslStream(
                            stream,
                            leaveInnerStreamOpen: false,
                            skipTlsVerify ? (_, _, _, _) => true : null);
                        await ssl.AuthenticateAsClientAsync(new SslClientAuthenticationOptions
                        {
                            TargetHost = rawHost,
                        }, connectCts.Token).ConfigureAwait(false);
                        stream = ssl;
                    }
                    return (sock, stream);
                }
                catch
                {
                    try { stream.Dispose(); } catch { }
                    try { sock.Dispose(); } catch { }
                    throw;
                }
            }

            var (upstreamSocket, upstreamStream) = await OpenUpstreamAsync(ct).ConfigureAwait(false);
            try
            {
                var listener = new TcpListener(IPAddress.Loopback, 0);
                listener.Start(1);
                var localPort = ((IPEndPoint)listener.LocalEndpoint).Port;
                // Bloccante 1: LocalRtspUrl never contains credentials
                var localRtspUrl = $"rtsp://127.0.0.1:{localPort}{pathAndQuery}";
                var localBaseNoUser = $"rtsp://127.0.0.1:{localPort}";
                var hostFormatted = rawHost.Contains(':') && !rawHost.StartsWith('[') ? $"[{rawHost}]" : rawHost;
                var upstreamScheme = isTls ? "rtsps" : "rtsp";
                var upstreamBaseUrl = $"{upstreamScheme}://{hostFormatted}:{remotePort}";
                var upstreamHostOnlyBaseUrl = $"{upstreamScheme}://{hostFormatted}";

                return new RtspLoopbackRelay(
                    listener,
                    localPort,
                    upstreamSocket,
                    upstreamStream,
                    OpenUpstreamAsync,
                    username,
                    password,
                    localRtspUrl,
                    localBaseNoUser,
                    upstreamBaseUrl,
                    upstreamHostOnlyBaseUrl);
            }
            catch
            {
                try { upstreamStream.Dispose(); } catch { }
                try { upstreamSocket.Dispose(); } catch { }
                throw;
            }
        }

        private async Task RunRelayAsync(CancellationToken ct)
        {
            Socket? clientSocket = null;
            try
            {
                clientSocket = await _listener.AcceptSocketAsync(ct).ConfigureAwait(false);
                clientSocket.NoDelay = true;
                try { _listener.Stop(); } catch { }

                await using var clientStream = new NetworkStream(clientSocket, ownsSocket: true);
                var c2s = PumpClientToUpstreamAsync(clientStream, ct);
                var s2c = PumpUpstreamToClientWithRedirectAndAuthAsync(clientStream, ct);
                await Task.WhenAny(c2s, s2c).ConfigureAwait(false);
                _stop.Cancel();
                try { await Task.WhenAll(c2s, s2c).ConfigureAwait(false); } catch { }
            }
            catch
            {
                // Relay closed or cancelled
            }
            finally
            {
                try { clientSocket?.Dispose(); } catch { }
                try { _upstream.Dispose(); } catch { }
                try { _upstreamSocket.Dispose(); } catch { }
            }
        }

        private async Task PumpClientToUpstreamAsync(Stream client, CancellationToken ct)
        {
            while (!ct.IsCancellationRequested)
            {
                var frame = await ReadRtspFrameOrMessageAsync(client, ct).ConfigureAwait(false);
                if (frame is null) break;

                if (frame.Value.IsRtp)
                {
                    await _upstreamWriteLock.WaitAsync(ct).ConfigureAwait(false);
                    try
                    {
                        await _upstream.WriteAsync(frame.Value.RawBytes, ct).ConfigureAwait(false);
                        await _upstream.FlushAsync(ct).ConfigureAwait(false);
                    }
                    finally
                    {
                        _upstreamWriteLock.Release();
                    }
                    continue;
                }

                var pending = PrepareClientRequest(frame.Value.HeaderText!, frame.Value.BodyBytes);
                _lastClientRequest = pending;
                var wireBytes = BuildWireRequestBytes(pending, _authChallenge);

                await _upstreamWriteLock.WaitAsync(ct).ConfigureAwait(false);
                try
                {
                    await _upstream.WriteAsync(wireBytes, ct).ConfigureAwait(false);
                    await _upstream.FlushAsync(ct).ConfigureAwait(false);
                }
                finally
                {
                    _upstreamWriteLock.Release();
                }
            }
        }

        private RtspPendingRequest PrepareClientRequest(string rawHeaders, byte[] body)
        {
            var lines = rawHeaders.Split(["\r\n"], StringSplitOptions.None);
            var reqLine = lines[0];
            var firstSpace = reqLine.IndexOf(' ');
            var lastSpace = reqLine.LastIndexOf(' ');
            var method = firstSpace > 0 ? reqLine[..firstSpace].Trim() : "OPTIONS";
            var rawUri = firstSpace > 0 && lastSpace > firstSpace ? reqLine[(firstSpace + 1)..lastSpace].Trim() : LocalRtspUrl;
            var version = lastSpace > 0 ? reqLine[(lastSpace + 1)..].Trim() : "RTSP/1.0";

            var upstreamUri = RewriteLocalUriToUpstream(rawUri);
            var sb = new StringBuilder();
            sb.Append(method).Append(' ').Append(upstreamUri).Append(' ').Append(version).Append("\r\n");
            for (var i = 1; i < lines.Length; i++)
            {
                var line = lines[i];
                if (string.IsNullOrEmpty(line)) continue;
                if (line.StartsWith("Authorization:", StringComparison.OrdinalIgnoreCase)) continue;
                var rewrittenLine = Regex.Replace(
                    line,
                    @"rtsp://(?:[^\s@/?#]+@)?127\.0\.0\.1:" + LocalPort,
                    _upstreamBaseUrl,
                    RegexOptions.IgnoreCase);
                sb.Append(rewrittenLine).Append("\r\n");
            }
            return new RtspPendingRequest(method, upstreamUri, sb.ToString(), body, Retried401: false);
        }

        private string RewriteLocalUriToUpstream(string rawUri)
        {
            if (rawUri == "*") return "*";
            return Regex.Replace(
                rawUri,
                @"^rtsp://(?:[^\s@/?#]+@)?127\.0\.0\.1:" + LocalPort,
                _upstreamBaseUrl,
                RegexOptions.IgnoreCase);
        }

        private byte[] BuildWireRequestBytes(RtspPendingRequest req, RtspAuthChallenge? challenge)
        {
            var sb = new StringBuilder(req.HeaderLinesWithoutAuth);
            if (challenge is not null && !string.IsNullOrEmpty(_username))
            {
                var auth = BuildRtspAuthorizationHeader(challenge, _username, _password, req.Method, req.UpstreamUri, ref _digestNc);
                sb.Append("Authorization: ").Append(auth).Append("\r\n");
            }
            sb.Append("\r\n");
            var headerBytes = Encoding.ASCII.GetBytes(sb.ToString());
            if (req.Body.Length == 0) return headerBytes;
            var combined = new byte[headerBytes.Length + req.Body.Length];
            Buffer.BlockCopy(headerBytes, 0, combined, 0, headerBytes.Length);
            Buffer.BlockCopy(req.Body, 0, combined, headerBytes.Length, req.Body.Length);
            return combined;
        }

        private async Task PumpUpstreamToClientWithRedirectAndAuthAsync(Stream client, CancellationToken ct)
        {
            var awaitingRetryResponse = false;
            while (!ct.IsCancellationRequested)
            {
                var frame = await ReadRtspFrameOrMessageAsync(_upstream, ct).ConfigureAwait(false);
                if (frame is null)
                {
                    if (awaitingRetryResponse
                        && _lastClientRequest is { } retryPending
                        && _authChallenge is { } savedChallenge)
                    {
                        awaitingRetryResponse = false;
                        await _upstreamWriteLock.WaitAsync(ct).ConfigureAwait(false);
                        try
                        {
                            try { _upstream.Dispose(); } catch { }
                            try { _upstreamSocket.Dispose(); } catch { }
                            var (newSock, newStream) = await _connectUpstream(ct).ConfigureAwait(false);
                            _upstreamSocket = newSock;
                            _upstream = newStream;
                            var retryBytes = BuildWireRequestBytes(retryPending, savedChallenge);
                            await _upstream.WriteAsync(retryBytes, ct).ConfigureAwait(false);
                            await _upstream.FlushAsync(ct).ConfigureAwait(false);
                        }
                        finally
                        {
                            _upstreamWriteLock.Release();
                        }
                        continue;
                    }
                    break;
                }
                awaitingRetryResponse = false;

                if (frame.Value.IsRtp)
                {
                    await client.WriteAsync(frame.Value.RawBytes, ct).ConfigureAwait(false);
                    await client.FlushAsync(ct).ConfigureAwait(false);
                    continue;
                }

                var headerText = frame.Value.HeaderText!;
                var bodyBytes = frame.Value.BodyBytes;

                // B-CAM: Block RTSP 3xx status, REDIRECT command, or any Location: header (including on 200 OK)
                if (ContainsRtspRedirect(headerText))
                {
                    _redirectBlocked = true;
                    _stop.Cancel();
                    try { _upstream.Dispose(); } catch { }
                    try { client.Dispose(); } catch { }
                    return;
                }

                // Bloccante 1: Handle 401 Unauthorized in C# (Basic & Digest) and retry transparently
                if (IsRtsp401(headerText)
                    && !string.IsNullOrEmpty(_username)
                    && _lastClientRequest is { Retried401: false } pending
                    && ParseWwwAuthenticate(headerText) is { } challenge)
                {
                    _authChallenge = challenge;
                    var retriedReq = pending with { Retried401 = true };
                    _lastClientRequest = retriedReq;
                    var retryBytes = BuildWireRequestBytes(retriedReq, challenge);

                    await _upstreamWriteLock.WaitAsync(ct).ConfigureAwait(false);
                    try
                    {
                        var sentOnExisting = false;
                        if (!ContainsConnectionClose(headerText))
                        {
                            try
                            {
                                await _upstream.WriteAsync(retryBytes, ct).ConfigureAwait(false);
                                await _upstream.FlushAsync(ct).ConfigureAwait(false);
                                sentOnExisting = true;
                                awaitingRetryResponse = true;
                            }
                            catch { }
                        }

                        if (!sentOnExisting)
                        {
                            try { _upstream.Dispose(); } catch { }
                            try { _upstreamSocket.Dispose(); } catch { }
                            var (newSock, newStream) = await _connectUpstream(ct).ConfigureAwait(false);
                            _upstreamSocket = newSock;
                            _upstream = newStream;
                            await _upstream.WriteAsync(retryBytes, ct).ConfigureAwait(false);
                            await _upstream.FlushAsync(ct).ConfigureAwait(false);
                        }
                    }
                    finally
                    {
                        _upstreamWriteLock.Release();
                    }
                    continue;
                }

                // Rewrite upstream base URLs in response headers and SDP body to localBaseNoUser
                var rewrittenBody = bodyBytes;
                if (bodyBytes.Length > 0 && headerText.Contains("application/sdp", StringComparison.OrdinalIgnoreCase))
                {
                    var sdpText = Encoding.UTF8.GetString(bodyBytes)
                        .Replace(_upstreamBaseUrl, _localBaseNoUser, StringComparison.OrdinalIgnoreCase)
                        .Replace(_upstreamHostOnlyBaseUrl, _localBaseNoUser, StringComparison.OrdinalIgnoreCase);
                    rewrittenBody = Encoding.UTF8.GetBytes(sdpText);
                }

                var rewrittenHeader = RewriteResponseHeaders(headerText, rewrittenBody.Length);
                var headerOut = Encoding.ASCII.GetBytes(rewrittenHeader);
                if (rewrittenBody.Length == 0)
                {
                    await client.WriteAsync(headerOut, ct).ConfigureAwait(false);
                }
                else
                {
                    var combinedOut = new byte[headerOut.Length + rewrittenBody.Length];
                    Buffer.BlockCopy(headerOut, 0, combinedOut, 0, headerOut.Length);
                    Buffer.BlockCopy(rewrittenBody, 0, combinedOut, headerOut.Length, rewrittenBody.Length);
                    await client.WriteAsync(combinedOut, ct).ConfigureAwait(false);
                }
                await client.FlushAsync(ct).ConfigureAwait(false);
            }
        }

        private string RewriteResponseHeaders(string headerText, int bodyLength)
        {
            var lines = headerText.Split(["\r\n"], StringSplitOptions.None);
            var sb = new StringBuilder();
            for (var i = 0; i < lines.Length; i++)
            {
                var line = lines[i];
                if (string.IsNullOrEmpty(line)) continue;
                if (line.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase))
                {
                    sb.Append("Content-Length: ").Append(bodyLength.ToString(System.Globalization.CultureInfo.InvariantCulture)).Append("\r\n");
                    continue;
                }
                var rewritten = line
                    .Replace(_upstreamBaseUrl, _localBaseNoUser, StringComparison.OrdinalIgnoreCase)
                    .Replace(_upstreamHostOnlyBaseUrl, _localBaseNoUser, StringComparison.OrdinalIgnoreCase);
                sb.Append(rewritten).Append("\r\n");
            }
            sb.Append("\r\n");
            return sb.ToString();
        }

        internal readonly record struct RtspFrame(bool IsRtp, byte[] RawBytes, string? HeaderText, byte[] BodyBytes);

        internal static async Task<RtspFrame?> ReadRtspFrameOrMessageAsync(Stream stream, CancellationToken ct)
        {
            try
            {
                var first = new byte[1];
                var r = await stream.ReadAsync(first.AsMemory(0, 1), ct).ConfigureAwait(false);
                if (r <= 0) return null;

                if (first[0] == (byte)'$')
                {
                    var hdr = new byte[4];
                    hdr[0] = (byte)'$';
                    if (!await ReadExactBytesAsync(stream, hdr.AsMemory(1, 3), ct).ConfigureAwait(false))
                        return null;
                    var len = (hdr[2] << 8) | hdr[3];
                    var pkt = new byte[4 + len];
                    Buffer.BlockCopy(hdr, 0, pkt, 0, 4);
                    if (len > 0 && !await ReadExactBytesAsync(stream, pkt.AsMemory(4, len), ct).ConfigureAwait(false))
                        return null;
                    return new RtspFrame(IsRtp: true, pkt, null, []);
                }

                using var headerMs = new MemoryStream();
                headerMs.WriteByte(first[0]);
                var one = new byte[1];
                var tail = (uint)first[0];
                while (headerMs.Length < 64 * 1024)
                {
                    var n = await stream.ReadAsync(one.AsMemory(0, 1), ct).ConfigureAwait(false);
                    if (n <= 0) break;
                    headerMs.WriteByte(one[0]);
                    tail = (tail << 8) | one[0];
                    if (tail == 0x0D0A0D0Au) break; // \r\n\r\n
                }

                var headerBytes = headerMs.ToArray();
                var headerText = Encoding.ASCII.GetString(headerBytes);
                var contentLength = ParseContentLength(headerText);
                var body = contentLength > 0 ? new byte[contentLength] : [];
                if (contentLength > 0 && !await ReadExactBytesAsync(stream, body.AsMemory(0, contentLength), ct).ConfigureAwait(false))
                    return null;
                return new RtspFrame(IsRtp: false, headerBytes, headerText, body);
            }
            catch (Exception ex) when (ex is IOException or SocketException or ObjectDisposedException)
            {
                return null;
            }
        }

        private static async Task<bool> ReadExactBytesAsync(Stream stream, Memory<byte> buffer, CancellationToken ct)
        {
            var offset = 0;
            while (offset < buffer.Length)
            {
                var n = await stream.ReadAsync(buffer[offset..], ct).ConfigureAwait(false);
                if (n <= 0) return false;
                offset += n;
            }
            return true;
        }

        private static int ParseContentLength(string headerText)
        {
            var m = Regex.Match(headerText, @"(?:^|\r?\n)Content-Length\s*:\s*([0-9]+)", RegexOptions.IgnoreCase);
            return m.Success && int.TryParse(m.Groups[1].Value, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var len)
                && len is >= 0 and <= 8 * 1024 * 1024
                ? len
                : 0;
        }

        private static bool IsRtsp401(string headerText) =>
            Regex.IsMatch(headerText, @"\ARTSP/1\.0\s+401\b", RegexOptions.IgnoreCase);

        private static bool ContainsConnectionClose(string headerText) =>
            Regex.IsMatch(headerText, @"(?:^|\r?\n)Connection\s*:\s*close\b", RegexOptions.IgnoreCase);

        internal static RtspAuthChallenge? ParseWwwAuthenticate(string headerText)
        {
            RtspAuthChallenge? basic = null;
            foreach (Match m in Regex.Matches(headerText, @"(?:^|\r?\n)WWW-Authenticate\s*:\s*([^\r\n]+)", RegexOptions.IgnoreCase))
            {
                var val = m.Groups[1].Value.Trim();
                if (val.StartsWith("Digest ", StringComparison.OrdinalIgnoreCase))
                {
                    var parms = ParseAuthParams(val[7..]);
                    if (parms.TryGetValue("realm", out var realm) && parms.TryGetValue("nonce", out var nonce))
                    {
                        parms.TryGetValue("opaque", out var opaque);
                        parms.TryGetValue("algorithm", out var alg);
                        parms.TryGetValue("qop", out var qop);
                        var qopAuth = !string.IsNullOrEmpty(qop)
                            && qop.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                                .Any(q => string.Equals(q, "auth", StringComparison.OrdinalIgnoreCase));
                        return new RtspAuthChallenge(true, realm, nonce, opaque, alg, qopAuth);
                    }
                }
                else if (val.StartsWith("Basic", StringComparison.OrdinalIgnoreCase))
                {
                    var parms = val.Length > 5 ? ParseAuthParams(val[5..]) : [];
                    parms.TryGetValue("realm", out var realm);
                    basic ??= new RtspAuthChallenge(false, realm ?? "", "", null, null, false);
                }
            }
            return basic;
        }

        private static Dictionary<string, string> ParseAuthParams(string raw)
        {
            var dict = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (Match m in Regex.Matches(raw, @"([A-Za-z0-9_-]+)\s*=\s*(?:""([^""]*)""|([^,\s]+))"))
            {
                var key = m.Groups[1].Value;
                var val = m.Groups[2].Success ? m.Groups[2].Value : m.Groups[3].Value;
                dict[key] = val;
            }
            return dict;
        }

        internal static string BuildRtspAuthorizationHeader(
            RtspAuthChallenge challenge,
            string username,
            string password,
            string method,
            string upstreamUri,
            ref int ncCounter)
        {
            if (!challenge.IsDigest)
            {
                var basicBytes = Encoding.UTF8.GetBytes($"{username}:{password}");
                return "Basic " + Convert.ToBase64String(basicBytes);
            }

            var alg = string.IsNullOrWhiteSpace(challenge.AlgorithmRaw) ? "MD5" : challenge.AlgorithmRaw.Trim();
            var useSha256 = alg.StartsWith("SHA-256", StringComparison.OrdinalIgnoreCase)
                || alg.StartsWith("SHA256", StringComparison.OrdinalIgnoreCase);
            var isSess = alg.EndsWith("-sess", StringComparison.OrdinalIgnoreCase);

            string HashHex(string input)
            {
                var bytes = Encoding.UTF8.GetBytes(input);
                var digest = useSha256 ? SHA256.HashData(bytes) : MD5.HashData(bytes);
                return Convert.ToHexStringLower(digest);
            }

            var ncVal = Interlocked.Increment(ref ncCounter);
            var ncHex = ncVal.ToString("x8", System.Globalization.CultureInfo.InvariantCulture);
            var cnonce = RandomNumberGenerator.GetHexString(16, lowercase: true);

            var ha1 = HashHex($"{username}:{challenge.Realm}:{password}");
            if (isSess)
                ha1 = HashHex($"{ha1}:{challenge.Nonce}:{cnonce}");

            var ha2 = HashHex($"{method}:{upstreamUri}");
            var response = challenge.QopAuth
                ? HashHex($"{ha1}:{challenge.Nonce}:{ncHex}:{cnonce}:auth:{ha2}")
                : HashHex($"{ha1}:{challenge.Nonce}:{ha2}");

            var sb = new StringBuilder();
            sb.Append($"Digest username=\"{username}\", realm=\"{challenge.Realm}\", nonce=\"{challenge.Nonce}\", uri=\"{upstreamUri}\", response=\"{response}\"");
            if (!string.IsNullOrWhiteSpace(challenge.AlgorithmRaw))
                sb.Append($", algorithm={challenge.AlgorithmRaw.Trim()}");
            if (!string.IsNullOrEmpty(challenge.Opaque))
                sb.Append($", opaque=\"{challenge.Opaque}\"");
            if (challenge.QopAuth)
                sb.Append($", qop=auth, nc={ncHex}, cnonce=\"{cnonce}\"");
            return sb.ToString();
        }

        internal static bool ContainsRtspRedirect(string text)
        {
            if (Regex.IsMatch(text, @"(?:^|\r?\n)RTSP/1\.0\s+3[0-9]{2}\b", RegexOptions.IgnoreCase))
                return true;
            if (Regex.IsMatch(text, @"(?:^|\r?\n)REDIRECT\s+\S+\s+RTSP/1\.0\b", RegexOptions.IgnoreCase))
                return true;
            if (Regex.IsMatch(text, @"\r?\nLocation\s*:\s*\S+", RegexOptions.IgnoreCase))
                return true;
            return false;
        }

        public void Dispose()
        {
            try { _stop.Cancel(); } catch { }
            try { _listener.Stop(); } catch { }
            try { _upstream.Dispose(); } catch { }
            try { _upstreamSocket.Dispose(); } catch { }
            try { _upstreamWriteLock.Dispose(); } catch { }
            try { _stop.Dispose(); } catch { }
        }
    }

    /// <summary>
    /// Parses a <c>host:port</c> or <c>[ipv6]:port</c> endpoint without normalizing ambiguous numeric IP literals,
    /// resolves the host via <see cref="ResolveAddressesAsync"/>, verifies that all resolved IPs satisfy the current
    /// policy, and sends the UDP datagram directly to <c>new IPEndPoint(verifiedIp, port)</c>.
    /// </summary>
    public static async Task<IPEndPoint> SendUdpAsync(
        ReadOnlyMemory<byte> datagram,
        string endpointOrHost,
        int? port = null,
        bool allowInternet = false,
        Func<string, CancellationToken, Task<IPAddress[]>>? resolve = null,
        CancellationToken ct = default)
    {
        if (!TryParseHostAndPort(endpointOrHost, port, out var rawHost, out var finalPort))
            throw new ArgumentException("Configure a valid host and port");

        var addresses = await ResolveAddressesAsync(rawHost, allowInternet, resolve, ct);
        var ep = new IPEndPoint(addresses[0], finalPort);
        using var socket = new Socket(ep.AddressFamily, SocketType.Dgram, ProtocolType.Udp);
        ScopedOnSocketConnect.Value?.Invoke(ep);
        await socket.SendToAsync(datagram, SocketFlags.None, ep, ct);
        return ep;
    }

    public static bool TryParseHostAndPort(string? rawEndpoint, int? explicitPort, out string rawHost, out int port)
    {
        rawHost = "";
        port = explicitPort ?? 0;
        if (string.IsNullOrWhiteSpace(rawEndpoint)) return false;
        var s = rawEndpoint.Trim();
        if (s.Any(char.IsControl)) return false;
        if (s.StartsWith("udp://", StringComparison.OrdinalIgnoreCase))
            s = s[6..];
        var slash = s.IndexOfAny(['/', '?', '#']);
        if (slash >= 0) s = s[..slash];
        if (s.Contains('@', StringComparison.Ordinal)) return false;

        if (s.StartsWith('['))
        {
            var close = s.IndexOf(']');
            if (close <= 1) return false;
            rawHost = s[1..close];
            var rest = s[(close + 1)..];
            if (rest.StartsWith(':'))
            {
                if (!int.TryParse(rest[1..], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out port))
                    return false;
            }
        }
        else
        {
            var colon = s.LastIndexOf(':');
            if (colon > 0 && s.IndexOf(':') == colon)
            {
                rawHost = s[..colon].Trim();
                if (!int.TryParse(s[(colon + 1)..], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out port))
                    return false;
            }
            else
            {
                rawHost = s;
            }
        }

        return !string.IsNullOrEmpty(rawHost) && port is > 0 and <= 65535;
    }

    public sealed record VerifiedStream(
        Uri FinalUri,
        Uri VerifiedIpUri,
        IPAddress VerifiedIp,
        string OriginalHostHeader,
        HttpResponseMessage? Response = null) : IDisposable
    {
        public void Dispose() => Response?.Dispose();
    }

    public sealed class VerifiedLiveStream(
        Uri finalUri,
        IPAddress verifiedIp,
        HttpResponseMessage response,
        Stream stream,
        HttpClient? ownedClient,
        bool isHlsManifest = false) : IDisposable
    {
        public Uri FinalUri { get; } = finalUri;
        public IPAddress VerifiedIp { get; } = verifiedIp;
        public HttpResponseMessage Response { get; } = response;
        public Stream Stream { get; } = stream;
        public bool IsHlsManifest { get; } = isHlsManifest;

        public void Dispose()
        {
            try { Stream.Dispose(); } catch { }
            try { Response.Dispose(); } catch { }
            try { ownedClient?.Dispose(); } catch { }
        }
    }

    private sealed class PrependStream(byte[] prefix, int count, Stream inner) : Stream
    {
        private int _offset;
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int countToRead)
        {
            if (_offset < count)
            {
                var n = Math.Min(countToRead, count - _offset);
                Buffer.BlockCopy(prefix, _offset, buffer, offset, n);
                _offset += n;
                return n;
            }
            return inner.Read(buffer, offset, countToRead);
        }
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (_offset < count)
            {
                var n = Math.Min(buffer.Length, count - _offset);
                prefix.AsMemory(_offset, n).CopyTo(buffer);
                _offset += n;
                return ValueTask.FromResult(n);
            }
            return inner.ReadAsync(buffer, cancellationToken);
        }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int countToWrite) => throw new NotSupportedException();
        protected override void Dispose(bool disposing)
        {
            if (disposing) inner.Dispose();
            base.Dispose(disposing);
        }
    }

    /// <summary>
    /// Downloads and opens an HTTP(S) audio/radio stream in C# through <see cref="NetworkGuard"/>:
    /// resolves and validates the initial URL and manually follows up to 5 HTTP redirect hops (<c>301</c>, <c>302</c>,
    /// <c>303</c>, <c>307</c>, <c>308</c>) with <c>AllowAutoRedirect = false</c>, re-validating every hop with
    /// <see cref="ResolveAddressesAsync"/>, and returns the live response <see cref="Stream"/> so external players
    /// (<c>ffplay -i pipe:0</c>) never make any network request or DNS lookup themselves (<c>B1</c>).
    /// </summary>
    public static async Task<VerifiedLiveStream> OpenVerifiedStreamAsync(
        string? rawUrl,
        bool allowInternet,
        Func<string, CancellationToken, Task<IPAddress[]>>? resolve = null,
        HttpClient? client = null,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(rawUrl))
            throw new NotLocalException("empty stream URL");
        var currentRaw = rawUrl.Trim();
        var firstHost = ExtractHost(currentRaw);
        if (string.IsNullOrEmpty(firstHost))
            throw new NotLocalException("invalid stream URL");
        if (!Uri.TryCreate(currentRaw, UriKind.Absolute, out var currentUri)
            || currentUri.Scheme is not ("http" or "https")
            || !string.IsNullOrEmpty(currentUri.UserInfo))
            throw new NotLocalException("stream URL must be http:// or https:// without credentials");

        using var headerCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        headerCts.CancelAfter(TimeSpan.FromSeconds(6));

        var firstIps = await ResolveAddressesAsync(currentRaw, allowInternet, resolve, headerCts.Token);
        var ownedHttp = client is null
            ? CreateHttpClient(() => allowInternet, resolve, timeout: Timeout.InfiniteTimeSpan, connectTimeout: TimeSpan.FromSeconds(5))
            : null;
        var http = client ?? ownedHttp!;

        try
        {
            const int maxRedirects = 5;
            for (var hop = 0; ; hop++)
            {
                var ips = hop == 0
                    ? firstIps
                    : await ResolveAddressesAsync(currentUri.OriginalString, allowInternet, resolve, headerCts.Token);
                var req = new HttpRequestMessage(HttpMethod.Get, currentUri);
                req.Headers.UserAgent.ParseAdd("PhoneBox/" + AppPaths.Version);
                var res = await http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, headerCts.Token);
                try
                {
                    var code = (int)res.StatusCode;
                    if (code is 301 or 302 or 303 or 307 or 308)
                    {
                        if (hop >= maxRedirects)
                        {
                            res.Dispose();
                            throw new HttpRequestException("too many redirects");
                        }
                        var loc = res.Headers.Location;
                        res.Dispose();
                        if (loc is null)
                            throw new HttpRequestException($"HTTP {code} without Location");
                        var nextUri = loc.IsAbsoluteUri ? loc : new Uri(currentUri, loc);
                        if (nextUri.Scheme is not ("http" or "https") || !string.IsNullOrEmpty(nextUri.UserInfo))
                            throw new NotLocalException("redirected to a disallowed scheme or URI");
                        currentUri = nextUri;
                        continue;
                    }

                    if (!res.IsSuccessStatusCode)
                    {
                        res.Dispose();
                        throw new HttpRequestException($"HTTP {code}");
                    }

                    var bodyStream = await res.Content.ReadAsStreamAsync(headerCts.Token);
                    var headBuf = new byte[64];
                    var headLen = 0;
                    try
                    {
                        headLen = await bodyStream.ReadAsync(headBuf.AsMemory(0, headBuf.Length), headerCts.Token);
                    }
                    catch { }
                    var headText = headLen > 0 ? Encoding.UTF8.GetString(headBuf, 0, headLen).TrimStart('\uFEFF').TrimStart() : "";
                    var isHls = HlsPlaylist.IsHlsUrl(currentUri)
                        || HlsPlaylist.IsHlsContentType(res.Content.Headers.ContentType?.MediaType)
                        || headText.StartsWith("#EXTM3U", StringComparison.Ordinal);
                    Stream wrappedStream = headLen > 0 ? new PrependStream(headBuf, headLen, bodyStream) : bodyStream;
                    var transferredHttp = ownedHttp;
                    ownedHttp = null;
                    return new VerifiedLiveStream(currentUri, ips[0], res, wrappedStream, transferredHttp, isHls);
                }
                catch
                {
                    res.Dispose();
                    throw;
                }
            }
        }
        catch
        {
            ownedHttp?.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Validates an HTTP(S) stream URL, manually follows up to 5 HTTP redirect hops (<c>301</c>, <c>302</c>, <c>303</c>,
    /// <c>307</c>, <c>308</c>) with <c>AllowAutoRedirect = false</c>, re-validates every hop with
    /// <see cref="ResolveAddressesAsync"/>, and returns the final URI rewritten to the verified literal
    /// <see cref="IPAddress"/> plus the open <see cref="HttpResponseMessage"/> so external players (<c>ffplay</c>, etc.)
    /// never perform DNS lookups or follow redirects on their own.
    /// </summary>
    public static async Task<VerifiedStream> ResolveVerifiedStreamAsync(
        string? rawUrl,
        bool allowInternet,
        Func<string, CancellationToken, Task<IPAddress[]>>? resolve = null,
        HttpClient? client = null,
        bool openConnection = true,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(rawUrl))
            throw new NotLocalException("empty stream URL");
        var currentRaw = rawUrl.Trim();
        var firstHost = ExtractHost(currentRaw);
        if (string.IsNullOrEmpty(firstHost))
            throw new NotLocalException("invalid stream URL");
        if (!Uri.TryCreate(currentRaw, UriKind.Absolute, out var currentUri)
            || currentUri.Scheme is not ("http" or "https")
            || !string.IsNullOrEmpty(currentUri.UserInfo))
            throw new NotLocalException("stream URL must be http:// or https:// without credentials");

        var firstIps = await ResolveAddressesAsync(currentRaw, allowInternet, resolve, ct);
        if (!openConnection)
        {
            var ipLit = BuildIpLiteralUri(currentUri, firstIps[0]);
            var hostHdr = currentUri.IsDefaultPort ? currentUri.IdnHost : $"{currentUri.IdnHost}:{currentUri.Port}";
            return new VerifiedStream(currentUri, ipLit, firstIps[0], hostHdr, null);
        }

        using var ownedHttp = client is null
            ? CreateHttpClient(() => allowInternet, resolve, timeout: TimeSpan.FromSeconds(6), connectTimeout: TimeSpan.FromSeconds(5))
            : null;
        var http = client ?? ownedHttp!;

        const int maxRedirects = 5;
        for (var hop = 0; ; hop++)
        {
            var ips = hop == 0
                ? firstIps
                : await ResolveAddressesAsync(currentUri.OriginalString, allowInternet, resolve, ct);
            var req = new HttpRequestMessage(HttpMethod.Get, currentUri);
            req.Headers.UserAgent.ParseAdd("PhoneBox/" + AppPaths.Version);
            var res = await http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
            try
            {
                var code = (int)res.StatusCode;
                if (code is 301 or 302 or 303 or 307 or 308)
                {
                    if (hop >= maxRedirects)
                    {
                        res.Dispose();
                        throw new HttpRequestException("too many redirects");
                    }
                    var loc = res.Headers.Location;
                    res.Dispose();
                    if (loc is null)
                        throw new HttpRequestException($"HTTP {code} without Location");
                    var nextUri = loc.IsAbsoluteUri ? loc : new Uri(currentUri, loc);
                    if (nextUri.Scheme is not ("http" or "https") || !string.IsNullOrEmpty(nextUri.UserInfo))
                        throw new NotLocalException("redirected to a disallowed scheme or URI");
                    currentUri = nextUri;
                    continue;
                }

                if (!res.IsSuccessStatusCode)
                {
                    res.Dispose();
                    throw new HttpRequestException($"HTTP {code}");
                }

                // Ownership of `res` transfers to VerifiedStream if caller passed a persistent `client`;
                // if `ownedHttp` was created here, dispose `res` now and return the verified IP-literal URI.
                var verifiedIp = ips[0];
                var ipUri = BuildIpLiteralUri(currentUri, verifiedIp);
                var hostHeader = currentUri.IsDefaultPort ? currentUri.IdnHost : $"{currentUri.IdnHost}:{currentUri.Port}";
                if (client is not null)
                    return new VerifiedStream(currentUri, ipUri, verifiedIp, hostHeader, res);
                res.Dispose();
                return new VerifiedStream(currentUri, ipUri, verifiedIp, hostHeader, null);
            }
            catch
            {
                res.Dispose();
                throw;
            }
        }
    }

    internal static Uri BuildIpLiteralUri(Uri uri, IPAddress ip)
    {
        var ipHost = ip.AddressFamily == AddressFamily.InterNetworkV6 ? $"[{ip}]" : ip.ToString();
        var builder = new UriBuilder(uri) { Host = ipHost };
        return builder.Uri;
    }

    internal static bool IsLanCandidateHostname(string host)
    {
        var normalized = host.TrimEnd('.');
        if (normalized.Length is 0 or > 253) return false;

        foreach (var wildcard in WildcardDnsSuffixes)
        {
            if (normalized.EndsWith(wildcard, StringComparison.OrdinalIgnoreCase)
                || normalized.Equals(wildcard[1..], StringComparison.OrdinalIgnoreCase))
                return false;
        }

        if (normalized.Equals("invalid", StringComparison.OrdinalIgnoreCase)
            || normalized.EndsWith(".invalid", StringComparison.OrdinalIgnoreCase))
            return false;

        if (normalized.Equals("localhost", StringComparison.OrdinalIgnoreCase))
            return true;

        foreach (var suffix in LocalSuffixes)
        {
            if (normalized.EndsWith(suffix, StringComparison.OrdinalIgnoreCase) && normalized.Length > suffix.Length)
                return IsValidHostname(normalized);
        }

        if (!normalized.Contains('.', StringComparison.Ordinal))
            return IsValidLabel(normalized);

        return false;
    }

    internal static string ExtractHost(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "";
        var s = raw.Trim();
        if (s.Any(char.IsControl)) return "";

        if (s.Contains("://", StringComparison.Ordinal))
        {
            if (s.StartsWith("webcal://", StringComparison.OrdinalIgnoreCase))
                s = "https://" + s[9..];
            else if (s.StartsWith("feed://", StringComparison.OrdinalIgnoreCase))
                s = "https://" + s[7..];

            if (!Uri.TryCreate(s, UriKind.Absolute, out var uri)) return "";
            if (!string.IsNullOrEmpty(uri.UserInfo)) return "";
            // Notice: Uri.TryCreate converts integer/octal/hex IPv4 forms like "http://2130706433/" into "127.0.0.1"!
            // Extract the raw authority host before Uri normalizes it so TryParseCanonicalIp can reject ambiguous IP forms.
            var afterScheme = s[(s.IndexOf("://", StringComparison.Ordinal) + 3)..];
            var endAuth = afterScheme.IndexOfAny(['/', '?', '#']);
            var authority = endAuth >= 0 ? afterScheme[..endAuth] : afterScheme;
            var rawAuthorityHost = StripPortFromAuthority(authority);
            if (TryParseCanonicalIp(rawAuthorityHost, out _, out var rawAmbiguous) && !rawAmbiguous)
                return rawAuthorityHost;
            if (rawAmbiguous)
                return rawAuthorityHost; // preserve ambiguous form so TryParseCanonicalIp rejects it
            return uri.IdnHost.Trim('[', ']');
        }

        var slash = s.IndexOfAny(['/', '?', '#']);
        if (slash >= 0) s = s[..slash];
        if (s.Contains('@', StringComparison.Ordinal)) return "";

        return StripPortFromAuthority(s);
    }

    private static string StripPortFromAuthority(string authority)
    {
        var s = authority.Trim();
        if (s.StartsWith('['))
        {
            var close = s.IndexOf(']');
            return close > 1 ? s[1..close] : "";
        }
        var firstColon = s.IndexOf(':');
        if (firstColon >= 0 && s.LastIndexOf(':') == firstColon)
            s = s[..firstColon];
        return s.Trim();
    }

    private static bool IsValidHostname(string host)
    {
        var labels = host.Split('.');
        return labels.Length > 0 && labels.All(IsValidLabel);
    }

    private static bool IsValidLabel(string label)
    {
        if (label.Length is 0 or > 63) return false;
        if (label[0] == '-' || label[^1] == '-') return false;
        foreach (var ch in label)
        {
            if (!char.IsAsciiLetterOrDigit(ch) && ch != '-' && ch != '_') return false;
        }
        return true;
    }
}
