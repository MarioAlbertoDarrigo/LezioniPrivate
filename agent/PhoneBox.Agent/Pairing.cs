using System.Security.Cryptography;
using System.Text;
using QRCoder;

namespace PhoneBox.Agent;

/// <summary>
/// Pairing a phone over Wi-Fi without USB:
/// <list type="bullet">
/// <item><b>QR Pairing</b>: 128-bit one-time code in a <c>phonebox://pair</c> URI with the TLS certificate SHA-256
/// fingerprint (<c>POST /api/pair/claim</c>). Completely independent of manual code attempts/lockouts.</item>
/// <item><b>Short Manual Code Pairing (<c>K3</c> + <c>S1</c> + <c>Bloccante 3</c>)</b>: 8-character unambiguous
/// alphanumeric code (<see cref="ManualAlphabet"/>), one-time use, 5-minute TTL, per-IP lockout after 5 failed tries
/// (which also regenerates the manual code automatically while keeping other LAN IPs and QR pairing unblocked),
/// progressive global backoff delay, and <c>PBKDF2-HMAC-SHA256</c> (100,000 iterations) mutual proof over the real TLS
/// certificate SHA-256 fingerprint plus a 6-digit SAS confirmation code (<c>POST /api/pair/exchange</c> then
/// <c>POST /api/pair/confirm</c>).</item>
/// </list>
/// </summary>
public sealed class PairingCodes
{
    public const long LifetimeMs = 5 * 60_000;
    public const long LockoutMs = 5 * 60_000;
    /// <summary>Wrong manual attempts from a single source IP before that IP is locked out for 5 minutes.</summary>
    public const int MaxFailures = 5;
    /// <summary>Total wrong manual attempts within the TTL across multiple source IPs before the manual code is automatically rotated.</summary>
    public const int GlobalRotationThreshold = 20;
    /// <summary>Wrong QR attempts before the 128-bit QR code is dropped.</summary>
    public const int MaxQrFailures = 10;
    public const string ManualAlphabet = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789";
    public const int ManualCodeLength = 8;
    public const int Pbkdf2Iterations = 100_000;

    /// <summary>Step delay (ms) per global manual failure for progressive non-blocking backoff (configurable in tests).</summary>
    public int BackoffStepMs { get; init; } = 100;
    public int MaxBackoffMs { get; init; } = 1500;

    private readonly Lock _lock = new();
    private byte[]? _code;
    private byte[]? _manualCode;
    private long _expiresAt;
    private int _qrFailures;
    private int _globalManualFailures;
    private readonly HashSet<string> _failedSourceIps = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, int> _ipFailures = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, long> _ipLockedUntil = new(StringComparer.OrdinalIgnoreCase);
    private byte[]? _pendingConfirmProof;
    private string? _pendingSasCode;
    private long _pendingExpiresAt;
    private long _claims;
    private long _qrClaims;
    private long _manualClaims;
    private string? _lastClaimMethod;
    private long _attempt; // numbers each Start, so a late cancel from an old dialog cannot end a newer pairing
    private Func<string>? _newCode; // null: the phone's 128-bit code; the browser panel's is short, for typing

    /// <summary>The browser panel's codes (#41): a store of their own, so a browser code never claims the phone's key on
    /// <c>/api/pair/claim</c> and starting one pairing never cancels the other.</summary>
    public static PairingCodes ForBrowsers() => new() { _newCode = BrowserPanel.NewCode };

    /// <summary>Generates an 8-character unambiguous alphanumeric manual pairing code using <see cref="RandomNumberGenerator"/>.</summary>
    public static string NewManualCode() =>
        string.Create(ManualCodeLength, 0, (span, _) =>
        {
            for (var i = 0; i < span.Length; i++)
                span[i] = ManualAlphabet[RandomNumberGenerator.GetInt32(ManualAlphabet.Length)];
        });

    /// <summary>Normalizes a user-typed manual code (strips spaces/dashes and uppercases ASCII letters).</summary>
    public static string? NormalizeManualCode(string? code)
    {
        if (string.IsNullOrWhiteSpace(code)) return null;
        var chars = code.Where(c => !char.IsWhiteSpace(c) && c != '-').Select(char.ToUpperInvariant).ToArray();
        return chars.Length == 0 ? null : new string(chars);
    }

    /// <summary>Formats an 8-character manual code as <c>ABCD-EFGH</c> for display.</summary>
    public static string FormatManualCode(string? code) =>
        code is { Length: 8 } ? $"{code[..4]}-{code[4..]}" : code ?? "";

    /// <summary>How many phones have paired with a code since the agent started (the settings page watches it).</summary>
    public long Claims => Interlocked.Read(ref _claims);
    /// <summary>How many phones have paired via QR code (<c>"QR"</c>) since the agent started.</summary>
    public long QrClaims => Interlocked.Read(ref _qrClaims);
    /// <summary>How many phones have paired via manual code + SAS confirmation (<c>"manual code + SAS"</c>) since the agent started.</summary>
    public long ManualClaims => Interlocked.Read(ref _manualClaims);
    /// <summary>The method used by the most recent completed pairing (<c>"QR"</c> or <c>"manual code + SAS"</c>).</summary>
    public string? LastClaimMethod
    {
        get { lock (_lock) return _lastClaimMethod; }
    }

    /// <summary>The active manual code (8 characters), or null when no pairing is active or it has been claimed/expired.</summary>
    public string? ManualCode
    {
        get
        {
            lock (_lock)
                return _manualCode is null ? null : Encoding.UTF8.GetString(_manualCode);
        }
    }

    /// <summary>The 6-digit SAS confirmation code currently waiting for user confirmation on the phone, or null.</summary>
    public string? PendingSasCode
    {
        get
        {
            lock (_lock)
                return _pendingSasCode;
        }
    }

    /// <summary>The expiration timestamp (Unix ms) of the active pairing code, or 0 when inactive.</summary>
    public long ExpiresAt
    {
        get
        {
            lock (_lock)
                return _code is null && _manualCode is null && _pendingConfirmProof is null ? 0 : _expiresAt;
        }
    }

    /// <summary>True when <paramref name="remoteIp"/> (default <c>"local"</c>) is in temporary lockout at <paramref name="nowMs"/>.</summary>
    public bool IsLockedOut(long nowMs, string remoteIp = "local")
    {
        var ipKey = NormalizeIpKey(remoteIp);
        lock (_lock)
            return _ipLockedUntil.TryGetValue(ipKey, out var until) && nowMs < until;
    }

    /// <summary>Progressive non-blocking global delay (ms) based on recent failed manual attempts.</summary>
    public int GetManualBackoffMs()
    {
        lock (_lock)
            return _globalManualFailures <= 0 || BackoffStepMs <= 0
                ? 0
                : Math.Min(MaxBackoffMs, _globalManualFailures * BackoffStepMs);
    }

    private static string NormalizeIpKey(string? remoteIp) =>
        string.IsNullOrWhiteSpace(remoteIp) ? "local" : remoteIp.Trim();

    /// <summary>Starts a new pairing; the previous code stops working.</summary>
    public (string Code, long ExpiresAt, long Attempt) Start(long nowMs)
    {
        var code = _newCode?.Invoke()
            ?? Convert.ToBase64String(RandomNumberGenerator.GetBytes(16)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        var manual = NewManualCode();
        lock (_lock)
        {
            _code = Encoding.UTF8.GetBytes(code);
            _manualCode = Encoding.UTF8.GetBytes(manual);
            _expiresAt = nowMs + LifetimeMs;
            _qrFailures = 0;
            _globalManualFailures = 0;
            _failedSourceIps.Clear();
            _ipFailures.Clear();
            _ipLockedUntil.Clear();
            _pendingConfirmProof = null;
            _pendingSasCode = null;
            _pendingExpiresAt = 0;
            return (code, _expiresAt, ++_attempt);
        }
    }

    /// <summary>Ends a pairing when its dialog closes; a newer pairing (another attempt) is left alone.</summary>
    public void Cancel(long attempt)
    {
        lock (_lock)
        {
            if (attempt == _attempt)
            {
                _code = null;
                _manualCode = null;
                _pendingConfirmProof = null;
                _pendingSasCode = null;
            }
        }
    }

    /// <summary>
    /// Claims the QR code (<c>POST /api/pair/claim</c>) or browser code.
    /// Completely independent of manual pairing attempts and per-IP manual lockouts.
    /// </summary>
    public bool Claim(string? code, long nowMs)
    {
        lock (_lock)
        {
            if (_code is null || string.IsNullOrEmpty(code)) return false;
            if (nowMs > _expiresAt)
            {
                _code = null;
                _manualCode = null;
                return false;
            }
            if (!CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(code), _code))
            {
                if (++_qrFailures >= MaxFailures) _code = null;
                return false;
            }
            _code = null; // one phone per code
            _manualCode = null;
            _pendingConfirmProof = null;
            _pendingSasCode = null;
            _lastClaimMethod = "QR";
            Interlocked.Increment(ref _qrClaims);
            Interlocked.Increment(ref _claims);
            return true;
        }
    }

    /// <summary>
    /// Rejects any legacy raw manual-code claim (<c>B-S1b</c>): manual pairing always requires the two-step
    /// <c>PBKDF2-HMAC-SHA256</c> certificate proof (<see cref="ExchangeManual"/>) + 6-digit SAS confirmation
    /// (<see cref="ConfirmManual"/>), and never issues a session token from a raw code alone.
    /// </summary>
    public bool RejectLegacyManualCodeAttempt(long nowMs, string remoteIp = "local")
    {
        var ipKey = NormalizeIpKey(remoteIp);
        lock (_lock)
        {
            RecordManualFailureLocked(ipKey, nowMs);
            return false;
        }
    }

    public sealed record ManualExchangeOutcome(bool Ok, string? ServerNonce = null, string? ServerProof = null, string? SasCode = null, bool LockedOut = false);

    /// <summary>
    /// Step 1 of <c>S1</c> anti-MITM manual pairing (<c>POST /api/pair/exchange</c>):
    /// verifies the client's <c>PBKDF2-HMAC-SHA256</c> proof over the server's real TLS certificate SHA-256 fingerprint
    /// and <paramref name="clientNonce"/> (without the client ever transmitting the raw manual code over the network).
    /// On success, burns the 8-character manual code, generates <c>serverNonce</c>, <c>serverProof</c> and the 6-digit
    /// <c>sasCode</c>, and awaits user confirmation at <see cref="ConfirmManual"/>.
    /// </summary>
    public ManualExchangeOutcome ExchangeManual(
        string? clientNonce,
        string? clientProof,
        string serverCertSha256,
        long nowMs,
        string remoteIp = "local")
    {
        var ipKey = NormalizeIpKey(remoteIp);
        string currentManual;
        lock (_lock)
        {
            if (_ipLockedUntil.TryGetValue(ipKey, out var lockedUntil) && nowMs < lockedUntil)
                return new(false, LockedOut: true);
            if (_manualCode is null)
                return new(false);
            if (nowMs > _expiresAt)
            {
                _manualCode = null;
                return new(false);
            }
            currentManual = Encoding.UTF8.GetString(_manualCode);
        }

        if (string.IsNullOrWhiteSpace(clientNonce) || clientNonce.Length is < 16 or > 128
            || string.IsNullOrWhiteSpace(clientProof) || clientProof.Length != 64
            || string.IsNullOrWhiteSpace(serverCertSha256))
        {
            lock (_lock) RecordManualFailureLocked(ipKey, nowMs);
            return new(false);
        }

        var certLower = serverCertSha256.Trim().ToLowerInvariant();
        var expectedClientProof = ComputeClientProof(currentManual, certLower, clientNonce.Trim());
        var providedProofBytes = Encoding.ASCII.GetBytes(clientProof.Trim().ToLowerInvariant());
        var expectedProofBytes = Encoding.ASCII.GetBytes(expectedClientProof);
        var proofValid = CryptographicOperations.FixedTimeEquals(providedProofBytes, expectedProofBytes);

        lock (_lock)
        {
            if (_ipLockedUntil.TryGetValue(ipKey, out var lockedUntil) && nowMs < lockedUntil)
                return new(false, LockedOut: true);
            if (_manualCode is null || nowMs > _expiresAt
                || !CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(currentManual), _manualCode))
                return new(false);

            if (!proofValid)
            {
                RecordManualFailureLocked(ipKey, nowMs);
                var nowLocked = _ipLockedUntil.TryGetValue(ipKey, out var u) && nowMs < u;
                return new(false, LockedOut: nowLocked);
            }

            // Valid proof over the real TLS certificate: burn the 8-char manual code and prepare Step 2 SAS confirmation
            _manualCode = null;
            _ipFailures.Remove(ipKey);
            var serverNonce = Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();
            var step2Key = DeriveStep2Key(currentManual, certLower, clientNonce.Trim(), serverNonce);
            var serverProof = ComputeServerProof(step2Key, certLower, clientNonce.Trim(), serverNonce);
            var confirmProof = ComputeConfirmProof(step2Key, certLower, clientNonce.Trim(), serverNonce);
            var sasCode = ComputeSasCode(step2Key, certLower, clientNonce.Trim(), serverNonce);

            _pendingConfirmProof = Encoding.ASCII.GetBytes(confirmProof);
            _pendingSasCode = sasCode;
            _pendingExpiresAt = _expiresAt;
            return new(true, serverNonce, serverProof, sasCode);
        }
    }

    /// <summary>
    /// Step 2 of <c>S1</c> anti-MITM manual pairing (<c>POST /api/pair/confirm</c>):
    /// completes the pairing after the user confirms the 6-digit SAS code on the phone.
    /// </summary>
    public bool ConfirmManual(string? confirmProof, long nowMs, string remoteIp = "local")
    {
        var ipKey = NormalizeIpKey(remoteIp);
        if (string.IsNullOrWhiteSpace(confirmProof)) return false;
        var provided = Encoding.ASCII.GetBytes(confirmProof.Trim().ToLowerInvariant());
        lock (_lock)
        {
            if (_ipLockedUntil.TryGetValue(ipKey, out var lockedUntil) && nowMs < lockedUntil)
                return false;
            if (_pendingConfirmProof is null)
                return false;
            if (nowMs > _pendingExpiresAt)
            {
                _pendingConfirmProof = null;
                _pendingSasCode = null;
                return false;
            }
            if (!CryptographicOperations.FixedTimeEquals(provided, _pendingConfirmProof))
            {
                RecordManualFailureLocked(ipKey, nowMs);
                return false;
            }
            _code = null;
            _manualCode = null;
            _pendingConfirmProof = null;
            _pendingSasCode = null;
            _lastClaimMethod = "manual code + SAS";
            Interlocked.Increment(ref _manualClaims);
            Interlocked.Increment(ref _claims);
            return true;
        }
    }

    private void RecordManualFailureLocked(string ipKey, long nowMs)
    {
        _globalManualFailures++;
        _failedSourceIps.Add(ipKey);
        var count = _ipFailures.GetValueOrDefault(ipKey) + 1;
        if (count >= MaxFailures)
        {
            _ipFailures.Remove(ipKey);
            _ipLockedUntil[ipKey] = nowMs + LockoutMs;
        }
        else
        {
            _ipFailures[ipKey] = count;
        }

        // Rotate the manual code ONLY when the global failure threshold within the TTL is reached across multiple source IPs
        // (never on a single IP's 5-failure lockout, so one noisy LAN host cannot endlessly rotate the code).
        if (_globalManualFailures >= GlobalRotationThreshold
            && _failedSourceIps.Count >= 2
            && _manualCode is not null
            && nowMs <= _expiresAt)
        {
            _manualCode = Encoding.UTF8.GetBytes(NewManualCode());
            _globalManualFailures = 0;
            _failedSourceIps.Clear();
            _pendingConfirmProof = null;
            _pendingSasCode = null;
        }
    }

    // ---------------------------------------------------------------- S1 cryptographic helpers (PBKDF2-HMAC-SHA256 + HMAC-SHA256)

    public static byte[] DeriveStep1Key(string normalizedManualCode, string certSha256Lower, string clientNonce)
    {
        var salt = Encoding.UTF8.GetBytes($"PhoneBox-ManualPair-Step1-v1|{certSha256Lower.ToLowerInvariant()}|{clientNonce}");
        return Rfc2898DeriveBytes.Pbkdf2(
            Encoding.UTF8.GetBytes(normalizedManualCode),
            salt,
            Pbkdf2Iterations,
            HashAlgorithmName.SHA256,
            32);
    }

    public static string ComputeClientProof(string normalizedManualCode, string certSha256Lower, string clientNonce)
    {
        var cert = certSha256Lower.ToLowerInvariant();
        var key = DeriveStep1Key(normalizedManualCode, cert, clientNonce);
        var msg = Encoding.UTF8.GetBytes($"client|{cert}|{clientNonce}");
        return Convert.ToHexString(HMACSHA256.HashData(key, msg)).ToLowerInvariant();
    }

    public static byte[] DeriveStep2Key(string normalizedManualCode, string certSha256Lower, string clientNonce, string serverNonce)
    {
        var salt = Encoding.UTF8.GetBytes($"PhoneBox-ManualPair-KDF-v1|{certSha256Lower.ToLowerInvariant()}|{clientNonce}|{serverNonce}");
        return Rfc2898DeriveBytes.Pbkdf2(
            Encoding.UTF8.GetBytes(normalizedManualCode),
            salt,
            Pbkdf2Iterations,
            HashAlgorithmName.SHA256,
            32);
    }

    public static string ComputeServerProof(byte[] step2Key, string certSha256Lower, string clientNonce, string serverNonce)
    {
        var msg = Encoding.UTF8.GetBytes($"server|{certSha256Lower.ToLowerInvariant()}|{clientNonce}|{serverNonce}");
        return Convert.ToHexString(HMACSHA256.HashData(step2Key, msg)).ToLowerInvariant();
    }

    public static string ComputeConfirmProof(byte[] step2Key, string certSha256Lower, string clientNonce, string serverNonce)
    {
        var msg = Encoding.UTF8.GetBytes($"confirm|{certSha256Lower.ToLowerInvariant()}|{clientNonce}|{serverNonce}");
        return Convert.ToHexString(HMACSHA256.HashData(step2Key, msg)).ToLowerInvariant();
    }

    public static string ComputeSasCode(byte[] step2Key, string certSha256Lower, string clientNonce, string serverNonce)
    {
        var msg = Encoding.UTF8.GetBytes($"sas|{certSha256Lower.ToLowerInvariant()}|{clientNonce}|{serverNonce}");
        var mac = HMACSHA256.HashData(step2Key, msg);
        var num = ((mac[0] & 0x7F) << 24) | (mac[1] << 16) | (mac[2] << 8) | mac[3];
        return (num % 1_000_000).ToString("D6");
    }

    public static string ComputeSasCode(string normalizedManualCode, string certSha256Lower, string clientNonce, string serverNonce)
    {
        var key = DeriveStep2Key(normalizedManualCode, certSha256Lower, clientNonce, serverNonce);
        return ComputeSasCode(key, certSha256Lower, clientNonce, serverNonce);
    }

    /// <summary>
    /// Reads the body of <c>POST /api/pair/claim</c>, <c>POST /api/pair/exchange</c> or <c>POST /api/pair/confirm</c>.
    /// </summary>
    internal static async Task<PairClaim?> ReadClaimBodyAsync(HttpRequest req)
    {
        PairClaim? body = null;
        try { body = await req.ReadFromJsonAsync<PairClaim>(); }
        catch (Exception e) when (e is System.Text.Json.JsonException or BadHttpRequestException or IOException
            or InvalidOperationException) { }
        return body;
    }

    internal static async Task<string?> ReadClaimCodeAsync(HttpRequest req)
    {
        var body = await ReadClaimBodyAsync(req);
        return body?.Code is { Length: > 0 and <= 64 } code ? code : null;
    }

    /// <summary>The fork's GitHub releases page for downloading the companion Android app.</summary>
    public const string ReleasesUrl = "https://github.com/MarioAlbertoDarrigo/LezioniPrivate/releases";

    /// <summary>
    /// The link in the QR code: 100% local URI scheme (<c>phonebox://pair</c>) with no external web server dependency.
    /// </summary>
    public static string Link(string pc, string fingerprint, int port, IEnumerable<string> hosts, string code) =>
        "phonebox://pair?v=1"
        + "&pc=" + Uri.EscapeDataString(pc)
        + "&fp=" + fingerprint
        + "&port=" + port
        + "&h=" + string.Join(",", hosts.Select(Uri.EscapeDataString))
        + "&c=" + code;

    /// <summary>
    /// The start of the certificate fingerprint ("AB12 CD34"): the settings page shows it next to the QR code and the
    /// phone shows it in its confirmation, so a pairing link from anyone else is easy to spot.
    /// </summary>
    public static string Check(string fingerprint) =>
        fingerprint.Length < 8 ? fingerprint.ToUpperInvariant() : $"{fingerprint[..4]} {fingerprint[4..8]}".ToUpperInvariant();

    /// <summary>A QR code as SVG markup (shown through an &lt;img&gt;, so it cannot run anything).</summary>
    public static string Svg(string text)
    {
        using var generator = new QRCodeGenerator();
        using var data = generator.CreateQrCode(text, QRCodeGenerator.ECCLevel.M);
        return new SvgQRCode(data).GetGraphic(8, "#000000", "#ffffff", drawQuietZones: true);
    }
}
